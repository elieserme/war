use std::collections::HashMap;
use std::io::Cursor;

use chrono::{DateTime, Utc};
use rust_decimal::Decimal;

use crate::core::ids::sao_paulo;

use super::{Cell, Column, ColKind, ReportData, ReportDef, TotalEntry, format_cell, format_number};

const A4_W: f64 = 595.28;
const A4_H: f64 = 841.89;
const MARGIN: f64 = 34.0;
const HEADER_H: f64 = 66.0;
const FOOTER_H: f64 = 24.0;
const ROW_PAD_Y: f64 = 4.0;
const CELL_PAD_X: f64 = 4.0;
const FONT_SIZE: f64 = 8.0;
const LINE_H: f64 = 10.5;
const TABLE_HEADER_H: f64 = 18.0;

pub struct PdfHeader {
    pub company_name: String,
    pub company_cnpj: String,
    pub logo: Option<Vec<u8>>,
    pub title: String,
    pub filters: String,
    pub generated_at: DateTime<Utc>,
    pub generated_by: Option<String>,
}

struct EmbeddedLogo {
    jpeg: Vec<u8>,
    width: u32,
    height: u32,
}

fn prepare_logo(raw: &[u8]) -> Option<EmbeddedLogo> {
    let img = image::load_from_memory(raw).ok()?;
    let resized = if img.width().max(img.height()) > 240 {
        img.thumbnail(240, 240)
    } else {
        img
    };
    let w = resized.width();
    let h = resized.height();
    // Flatten alpha onto white background so JPEG looks clean on white paper
    let rgba = resized.to_rgba8();
    let mut rgb = image::RgbImage::new(w, h);
    for (x, y, p) in rgba.enumerate_pixels() {
        let a = p.0[3] as u32;
        let inv = 255 - a;
        let r = ((p.0[0] as u32 * a + 255 * inv) / 255) as u8;
        let g = ((p.0[1] as u32 * a + 255 * inv) / 255) as u8;
        let b = ((p.0[2] as u32 * a + 255 * inv) / 255) as u8;
        rgb.put_pixel(x, y, image::Rgb([r, g, b]));
    }
    let mut buf = Cursor::new(Vec::new());
    let mut enc = image::codecs::jpeg::JpegEncoder::new_with_quality(&mut buf, 85);
    enc.encode_image(&rgb).ok()?;
    Some(EmbeddedLogo {
        jpeg: buf.into_inner(),
        width: w,
        height: h,
    })
}

/// Maps Unicode codepoints to Windows-1252 (WinAnsiEncoding) single bytes for PDF standard Type1 fonts.
fn win_ansi_byte(ch: char) -> u8 {
    let c = ch as u32;
    if (0x20..=0x7E).contains(&c) || (0xA0..=0xFF).contains(&c) {
        return c as u8;
    }
    match ch {
        '€' => 0x80,
        '‚' => 0x82,
        'ƒ' => 0x83,
        '„' => 0x84,
        '…' => 0x85,
        '†' => 0x86,
        '‡' => 0x87,
        'ˆ' => 0x88,
        '‰' => 0x89,
        'Š' => 0x8A,
        '‹' => 0x8B,
        'Œ' => 0x8C,
        'Ž' => 0x8E,
        '‘' => 0x91,
        '’' => 0x92,
        '“' => 0x93,
        '”' => 0x94,
        '•' => 0x95,
        '–' => 0x96,
        '—' => 0x97,
        '˜' => 0x98,
        '™' => 0x99,
        'š' => 0x9A,
        '›' => 0x9B,
        'œ' => 0x9C,
        'ž' => 0x9E,
        'Ÿ' => 0x9F,
        _ => b'?',
    }
}

fn pdf_escape(text: &str) -> String {
    let mut out = String::with_capacity(text.len() + 8);
    out.push('(');
    for ch in text.chars() {
        let b = win_ansi_byte(ch);
        match b {
            b'(' => out.push_str("\\("),
            b')' => out.push_str("\\)"),
            b'\\' => out.push_str("\\\\"),
            0x20..=0x7E => out.push(b as char),
            _ => out.push_str(&format!("\\{:03o}", b)),
        }
    }
    out.push(')');
    out
}

/// Approximate Helvetica glyph width in thousandths of em (WinAnsi).
fn char_width(ch: char, bold: bool) -> f64 {
    let w = match ch {
        ' ' | '!' | 'i' | 'l' | 'I' | '|' | '.' | ',' | ':' | ';' | '\'' | 'í' | 'ì' | 'î' => 278.0,
        'f' | 'j' | 'r' | 't' | '(' | ')' | '[' | ']' | '/' | '-' | '·' => 333.0,
        's' | 'c' | 'k' | 'v' | 'x' | 'y' | 'z' | 'ç' => 500.0,
        'a' | 'b' | 'd' | 'e' | 'g' | 'h' | 'n' | 'o' | 'p' | 'q' | 'u' | '0'..='9'
        | 'á' | 'à' | 'â' | 'ã' | 'é' | 'ê' | 'ó' | 'ô' | 'õ' | 'ú' | 'ü' => 556.0,
        'w' | 'A' | 'B' | 'C' | 'D' | 'E' | 'F' | 'H' | 'K' | 'N' | 'P' | 'R' | 'S' | 'T'
        | 'U' | 'V' | 'X' | 'Y' | 'Z' | 'Á' | 'À' | 'Â' | 'Ã' | 'É' | 'Ê' | 'Ó' | 'Ô' | 'Õ'
        | 'Ú' | 'Ç' => 667.0,
        'G' | 'O' | 'Q' => 778.0,
        'm' | 'M' => 833.0,
        'W' | '%' => 944.0,
        '—' | '…' => 1000.0,
        _ => 556.0,
    };
    if bold { w * 1.05 } else { w }
}

fn text_width(text: &str, size: f64, bold: bool) -> f64 {
    text.chars().map(|c| char_width(c, bold)).sum::<f64>() * size / 1000.0
}

fn wrap_text(text: &str, max_width: f64, size: f64, bold: bool) -> Vec<String> {
    let clean = text.replace('\r', "");
    if clean.trim().is_empty() {
        return vec![String::new()];
    }
    let mut lines = Vec::new();
    for para in clean.split('\n') {
        let mut current = String::new();
        for word in para.split_whitespace() {
            let candidate = if current.is_empty() {
                word.to_string()
            } else {
                format!("{current} {word}")
            };
            if text_width(&candidate, size, bold) <= max_width {
                current = candidate;
            } else {
                if !current.is_empty() {
                    lines.push(current);
                }
                // Break overly long single word if needed
                if text_width(word, size, bold) <= max_width {
                    current = word.to_string();
                } else {
                    let mut chunk = String::new();
                    for ch in word.chars() {
                        let mut next = chunk.clone();
                        next.push(ch);
                        if text_width(&next, size, bold) > max_width && !chunk.is_empty() {
                            lines.push(chunk);
                            chunk = ch.to_string();
                        } else {
                            chunk = next;
                        }
                    }
                    current = chunk;
                }
            }
        }
        if !current.is_empty() || lines.is_empty() {
            lines.push(current);
        }
    }
    if lines.is_empty() {
        lines.push(String::new());
    }
    lines
}

fn is_numeric_col(kind: ColKind) -> bool {
    matches!(
        kind,
        ColKind::Money | ColKind::Quantity | ColKind::Percent | ColKind::Integer
    )
}

fn compute_column_widths(columns: &[Column], total_width: f64) -> Vec<f64> {
    if columns.is_empty() {
        return Vec::new();
    }
    let weights: Vec<f64> = columns
        .iter()
        .map(|c| match c.kind {
            ColKind::Text => {
                if matches!(
                    c.key,
                    "name" | "description" | "customer" | "partner" | "product" | "category" | "notes"
                ) {
                    2.2
                } else {
                    1.2
                }
            }
            ColKind::Money => 1.05,
            ColKind::Quantity => 0.85,
            ColKind::Percent => 0.75,
            ColKind::Integer => 0.65,
            ColKind::Date => 0.9,
            ColKind::DateTime => 1.15,
        })
        .collect();
    let sum: f64 = weights.iter().sum();
    weights.into_iter().map(|w| total_width * (w / sum)).collect()
}

struct PageBuilder {
    width: f64,
    height: f64,
    pages: Vec<String>,
    current: String,
    y: f64,
    has_logo: bool,
    logo_dims: (u32, u32),
}

impl PageBuilder {
    fn new(landscape: bool, logo: Option<&EmbeddedLogo>) -> Self {
        let (width, height) = if landscape {
            (A4_H, A4_W)
        } else {
            (A4_W, A4_H)
        };
        Self {
            width,
            height,
            pages: Vec::new(),
            current: String::new(),
            y: height - MARGIN,
            has_logo: logo.is_some(),
            logo_dims: logo.map(|l| (l.width, l.height)).unwrap_or((0, 0)),
        }
    }

    fn content_width(&self) -> f64 {
        self.width - 2.0 * MARGIN
    }

    fn min_y(&self) -> f64 {
        MARGIN + FOOTER_H
    }

    fn start_page(&mut self, header: &PdfHeader, columns: &[Column], col_widths: &[f64]) {
        if !self.current.is_empty() {
            let page = std::mem::take(&mut self.current);
            self.pages.push(page);
        }
        let top = self.height - MARGIN;
        let mut text_x = MARGIN;

        // Optional logo on top-left
        if self.has_logo && self.logo_dims.0 > 0 && self.logo_dims.1 > 0 {
            let max_h = 34.0;
            let max_w = 80.0;
            let scale = (max_w / self.logo_dims.0 as f64).min(max_h / self.logo_dims.1 as f64);
            let draw_w = self.logo_dims.0 as f64 * scale;
            let draw_h = self.logo_dims.1 as f64 * scale;
            let draw_y = top - draw_h;
            self.current.push_str(&format!(
                "q {draw_w:.2} 0 0 {draw_h:.2} {MARGIN:.2} {draw_y:.2} cm /Im1 Do Q\n"
            ));
            text_x = MARGIN + draw_w + 10.0;
        }

        // Company name & CNPJ
        self.draw_text(text_x, top - 11.0, 11.0, "F2", &header.company_name, (0.12, 0.14, 0.18));
        if !header.company_cnpj.is_empty() {
            self.draw_text(
                text_x,
                top - 22.0,
                8.0,
                "F1",
                &format!("CNPJ: {}", header.company_cnpj),
                (0.4, 0.44, 0.5),
            );
        }

        // Report title right-aligned
        let title_w = text_width(&header.title, 12.0, true);
        let right_x = self.width - MARGIN;
        self.draw_text(
            (right_x - title_w).max(text_x + 80.0),
            top - 12.0,
            12.0,
            "F2",
            &header.title,
            (0.08, 0.1, 0.14),
        );

        // Filters line
        if !header.filters.is_empty() {
            let filter_lines = wrap_text(&header.filters, self.content_width(), 7.5, false);
            let line = filter_lines.first().map(String::as_str).unwrap_or("");
            self.draw_text(MARGIN, top - 44.0, 7.5, "F3", line, (0.35, 0.38, 0.45));
        }

        // Divider rule
        let rule_y = top - HEADER_H + 12.0;
        self.current.push_str(&format!(
            "0.82 0.85 0.89 RG 0.6 w {MARGIN:.2} {rule_y:.2} m {right_x:.2} {rule_y:.2} l S\n"
        ));

        self.y = rule_y - 8.0;

        // Draw table column header bar
        if !columns.is_empty() {
            let bar_y = self.y - TABLE_HEADER_H;
            let cw = self.content_width();
            self.current.push_str(&format!(
                "0.93 0.95 0.97 rg {MARGIN:.2} {bar_y:.2} {cw:.2} {TABLE_HEADER_H:.2} re f\n"
            ));
            let mut x = MARGIN;
            for (col, &w) in columns.iter().zip(col_widths.iter()) {
                let txt = col.label;
                let tx = if is_numeric_col(col.kind) {
                    let tw = text_width(txt, 7.5, true);
                    (x + w - CELL_PAD_X - tw).max(x + CELL_PAD_X)
                } else {
                    x + CELL_PAD_X
                };
                self.draw_text(tx, bar_y + 5.5, 7.5, "F2", txt, (0.15, 0.2, 0.28));
                x += w;
            }
            self.y = bar_y - 2.0;
        }
    }

    fn draw_text(
        &mut self,
        x: f64,
        y: f64,
        size: f64,
        font: &str,
        text: &str,
        rgb: (f64, f64, f64),
    ) {
        self.current.push_str(&format!(
            "{:.2} {:.2} {:.2} rg BT /{font} {size:.1} Tf {x:.2} {y:.2} Td {} Tj ET\n",
            rgb.0,
            rgb.1,
            rgb.2,
            pdf_escape(text)
        ));
    }

    fn ensure_space(
        &mut self,
        needed: f64,
        header: &PdfHeader,
        columns: &[Column],
        col_widths: &[f64],
    ) {
        if self.y - needed < self.min_y() {
            self.start_page(header, columns, col_widths);
        }
    }

    fn draw_group_header(&mut self, label: &str, header: &PdfHeader, columns: &[Column], col_widths: &[f64]) {
        let h = 16.0;
        self.ensure_space(h + 18.0, header, columns, col_widths);
        let top = self.y;
        let rect_y = top - h;
        let cw = self.content_width();
        self.current.push_str(&format!(
            "0.96 0.97 0.99 rg {MARGIN:.2} {rect_y:.2} {cw:.2} {h:.2} re f\n"
        ));
        self.draw_text(MARGIN + 4.0, rect_y + 4.5, 8.5, "F2", label, (0.1, 0.18, 0.32));
        self.y = rect_y - 2.0;
    }

    fn draw_row(
        &mut self,
        cells: &[String],
        columns: &[Column],
        col_widths: &[f64],
        bold: bool,
        shaded: bool,
        top_border: bool,
        header: &PdfHeader,
    ) {
        let font = if bold { "F2" } else { "F1" };
        let wrapped: Vec<Vec<String>> = cells
            .iter()
            .zip(col_widths.iter())
            .map(|(txt, &w)| wrap_text(txt, (w - 2.0 * CELL_PAD_X).max(16.0), FONT_SIZE, bold))
            .collect();
        let max_lines = wrapped.iter().map(|v| v.len()).max().unwrap_or(1).max(1);
        let row_h = (max_lines as f64) * LINE_H + 2.0 * ROW_PAD_Y;

        self.ensure_space(row_h, header, columns, col_widths);
        let rect_y = self.y - row_h;
        let cw = self.content_width();

        if shaded {
            self.current.push_str(&format!(
                "0.98 0.98 0.99 rg {MARGIN:.2} {rect_y:.2} {cw:.2} {row_h:.2} re f\n"
            ));
        }
        if top_border {
            let right = MARGIN + cw;
            self.current.push_str(&format!(
                "0.7 0.74 0.8 RG 0.6 w {MARGIN:.2} {:.2} m {right:.2} {:.2} l S\n",
                self.y, self.y
            ));
        }

        let mut x = MARGIN;
        for ((lines, col), &w) in wrapped.iter().zip(columns.iter()).zip(col_widths.iter()) {
            let right_align = is_numeric_col(col.kind);
            for (li, line) in lines.iter().enumerate() {
                let ly = self.y - ROW_PAD_Y - FONT_SIZE - (li as f64) * LINE_H;
                let lx = if right_align {
                    let tw = text_width(line, FONT_SIZE, bold);
                    (x + w - CELL_PAD_X - tw).max(x + CELL_PAD_X)
                } else {
                    x + CELL_PAD_X
                };
                self.draw_text(lx, ly, FONT_SIZE, font, line, (0.12, 0.14, 0.18));
            }
            x += w;
        }

        // Subtle row bottom hairline
        let right = MARGIN + cw;
        self.current.push_str(&format!(
            "0.91 0.93 0.95 RG 0.35 w {MARGIN:.2} {rect_y:.2} m {right:.2} {rect_y:.2} l S\n"
        ));
        self.y = rect_y;
    }

    fn finish(mut self, header: &PdfHeader, logo: Option<EmbeddedLogo>) -> Vec<u8> {
        if !self.current.is_empty() {
            let page = std::mem::take(&mut self.current);
            self.pages.push(page);
        }
        if self.pages.is_empty() {
            self.pages.push(String::new());
        }

        let total_pages = self.pages.len();
        let emitted = header
            .generated_at
            .with_timezone(&sao_paulo())
            .format("%d/%m/%Y %H:%M")
            .to_string();
        let left_footer = match &header.generated_by {
            Some(name) if !name.trim().is_empty() => {
                format!("Emitido em {emitted} por {}", name.trim())
            }
            _ => format!("Emitido em {emitted}"),
        };
        let cw = self.content_width();
        let right_x = MARGIN + cw;
        let line_y = MARGIN + FOOTER_H - 6.0;
        let text_y = MARGIN + 6.0;

        for (idx, stream) in self.pages.iter_mut().enumerate() {
            let page_num = format!("Página {} de {total_pages}", idx + 1);
            let pw = text_width(&page_num, 7.5, false);
            stream.push_str(&format!(
                "0.84 0.87 0.9 RG 0.5 w {MARGIN:.2} {line_y:.2} m {right_x:.2} {line_y:.2} l S\n"
            ));
            stream.push_str(&format!(
                "0.45 0.48 0.54 rg BT /F1 7.5 Tf {MARGIN:.2} {text_y:.2} Td {} Tj ET\n",
                pdf_escape(&left_footer)
            ));
            stream.push_str(&format!(
                "0.45 0.48 0.54 rg BT /F1 7.5 Tf {:.2} {text_y:.2} Td {} Tj ET\n",
                right_x - pw,
                pdf_escape(&page_num)
            ));
        }

        build_pdf_document(self.width, self.height, &self.pages, logo.as_ref())
    }
}

/// Assembles a standards-compliant PDF 1.4 binary document with cross-reference table.
fn build_pdf_document(
    width: f64,
    height: f64,
    page_streams: &[String],
    logo: Option<&EmbeddedLogo>,
) -> Vec<u8> {
    // Object IDs:
    // 1: Catalog
    // 2: Pages
    // 3: Font F1 (Helvetica)
    // 4: Font F2 (Helvetica-Bold)
    // 5: Font F3 (Helvetica-Oblique)
    // 6 (optional): Image XObject Im1
    // Then pairs of (Page, ContentStream) for each page.
    let mut objects: Vec<Vec<u8>> = Vec::new();
    let has_logo = logo.is_some();
    let first_page_obj = if has_logo { 7 } else { 6 };

    let mut page_refs = Vec::with_capacity(page_streams.len());
    for i in 0..page_streams.len() {
        page_refs.push(format!("{} 0 R", first_page_obj + i * 2));
    }

    objects.push(b"<< /Type /Catalog /Pages 2 0 R >>".to_vec());
    objects.push(
        format!(
            "<< /Type /Pages /Kids [{}] /Count {} >>",
            page_refs.join(" "),
            page_streams.len()
        )
        .into_bytes(),
    );
    objects.push(b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>".to_vec());
    objects.push(b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>".to_vec());
    objects.push(b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Oblique /Encoding /WinAnsiEncoding >>".to_vec());

    if let Some(img) = logo {
        let mut obj = format!(
            "<< /Type /XObject /Subtype /Image /Width {} /Height {} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {} >>\nstream\n",
            img.width,
            img.height,
            img.jpeg.len()
        )
        .into_bytes();
        obj.extend_from_slice(&img.jpeg);
        obj.extend_from_slice(b"\nendstream");
        objects.push(obj);
    }

    let xobj_res = if has_logo {
        " /XObject << /Im1 6 0 R >>"
    } else {
        ""
    };

    for (i, stream) in page_streams.iter().enumerate() {
        let content_obj_num = first_page_obj + i * 2 + 1;
        let page_dict = format!(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width:.2} {height:.2}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >>{xobj_res} >> /Contents {content_obj_num} 0 R >>"
        );
        objects.push(page_dict.into_bytes());

        let bytes = stream.as_bytes();
        let mut content = format!("<< /Length {} >>\nstream\n", bytes.len()).into_bytes();
        content.extend_from_slice(bytes);
        content.extend_from_slice(b"\nendstream");
        objects.push(content);
    }

    let mut out = Vec::with_capacity(8192);
    out.extend_from_slice(b"%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");

    let mut offsets = Vec::with_capacity(objects.len());
    for (idx, body) in objects.iter().enumerate() {
        offsets.push(out.len());
        out.extend_from_slice(format!("{} 0 obj\n", idx + 1).as_bytes());
        out.extend_from_slice(body);
        out.extend_from_slice(b"\nendobj\n");
    }

    let xref_offset = out.len();
    out.extend_from_slice(format!("xref\n0 {}\n0000000000 65535 f \n", objects.len() + 1).as_bytes());
    for off in offsets {
        out.extend_from_slice(format!("{off:010} 00000 n \n").as_bytes());
    }
    out.extend_from_slice(
        format!(
            "trailer\n<< /Size {} /Root 1 0 R >>\nstartxref\n{xref_offset}\n%%EOF\n",
            objects.len() + 1
        )
        .as_bytes(),
    );
    out
}

/// Renders a report into a PDF-1.4 byte buffer.
pub fn render_pdf(
    report: &ReportDef,
    data: &ReportData,
    totals: &[TotalEntry],
    header: &PdfHeader,
) -> Vec<u8> {
    let logo = header.logo.as_deref().and_then(prepare_logo);
    let mut pb = PageBuilder::new(report.landscape, logo.as_ref());
    let col_widths = compute_column_widths(&data.columns, pb.content_width());

    pb.start_page(header, &data.columns, &col_widths);

    if data.rows.is_empty() {
        pb.draw_text(
            MARGIN + 4.0,
            pb.y - 16.0,
            9.0,
            "F3",
            "Nenhum registro encontrado para os filtros informados.",
            (0.42, 0.45, 0.52),
        );
        pb.y -= 28.0;
    } else if !report.group.is_empty() {
        let mut current_group: Option<String> = None;
        let mut group_sums: HashMap<&'static str, Decimal> = HashMap::new();
        let mut row_idx = 0usize;

        let flush_subtotal =
            |pb: &mut PageBuilder, sums: &HashMap<&'static str, Decimal>, cols: &[Column]| {
                if !cols.iter().any(|c| c.sum) {
                    return;
                }
                let cells: Vec<String> = cols
                    .iter()
                    .enumerate()
                    .map(|(i, c)| {
                        if i == 0 {
                            "Subtotal".to_string()
                        } else if c.sum {
                            format_number(sums.get(c.key).copied().unwrap_or(Decimal::ZERO), c.kind)
                        } else {
                            String::new()
                        }
                    })
                    .collect();
                pb.draw_row(&cells, cols, &col_widths, true, true, true, header);
            };

        for row in &data.rows {
            let g = row
                .get("group")
                .map(|c| c.as_text())
                .unwrap_or_else(|| "Sem grupo".to_string());
            if current_group.as_deref() != Some(g.as_str()) {
                if current_group.is_some() {
                    flush_subtotal(&mut pb, &group_sums, &data.columns);
                    group_sums.clear();
                }
                pb.draw_group_header(&format!("{}: {g}", report.group), header, &data.columns, &col_widths);
                current_group = Some(g);
                row_idx = 0;
            }
            let cells: Vec<String> = data
                .columns
                .iter()
                .map(|c| {
                    let cell = row.get(c.key);
                    if c.sum {
                        if let Some(n) = cell.and_then(Cell::as_decimal) {
                            *group_sums.entry(c.key).or_insert(Decimal::ZERO) += n;
                        }
                    }
                    cell.map(|v| format_cell(v, c.kind)).unwrap_or_default()
                })
                .collect();
            pb.draw_row(
                &cells,
                &data.columns,
                &col_widths,
                false,
                row_idx % 2 == 1,
                false,
                header,
            );
            row_idx += 1;
        }
        if current_group.is_some() {
            flush_subtotal(&mut pb, &group_sums, &data.columns);
        }
    } else {
        for (idx, row) in data.rows.iter().enumerate() {
            let cells: Vec<String> = data
                .columns
                .iter()
                .map(|c| {
                    row.get(c.key)
                        .map(|v| format_cell(v, c.kind))
                        .unwrap_or_default()
                })
                .collect();
            pb.draw_row(
                &cells,
                &data.columns,
                &col_widths,
                false,
                idx % 2 == 1,
                false,
                header,
            );
        }
    }

    // Grand totals row if any column is summed
    if !data.rows.is_empty() && data.columns.iter().any(|c| c.sum) {
        let total_map: HashMap<&str, &Cell> =
            totals.iter().map(|t| (t.key.as_str(), &t.value)).collect();
        let cells: Vec<String> = data
            .columns
            .iter()
            .enumerate()
            .map(|(i, c)| {
                if i == 0 {
                    format!("Total ({} registros)", data.rows.len())
                } else if c.sum {
                    total_map
                        .get(c.key)
                        .map(|v| format_cell(v, c.kind))
                        .unwrap_or_default()
                } else {
                    String::new()
                }
            })
            .collect();
        pb.draw_row(&cells, &data.columns, &col_widths, true, true, true, header);
    }

    // Notes block
    if !data.notes.is_empty() {
        pb.y -= 8.0;
        let max_w = pb.content_width();
        for note in &data.notes {
            let lines = wrap_text(note, max_w, 7.5, false);
            for line in lines {
                pb.ensure_space(12.0, header, &data.columns, &col_widths);
                pb.draw_text(MARGIN, pb.y - 9.0, 7.5, "F3", &line, (0.38, 0.42, 0.48));
                pb.y -= 10.5;
            }
        }
    }

    pb.finish(header, logo)
}
