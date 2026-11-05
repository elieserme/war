//! The PDF of a report (02 §17): the header (logo, company, title, filters) on every page,
//! the table of the visible columns with group subtotals and the totals, the notes, and the
//! footer (when and by whom, pages). A4, margins of 24 pt, 8 pt in the body. The text is in
//! the standard Helvetica of every reader (WinAnsi), so nothing needs to be embedded and
//! the accents of Portuguese are kept.

use std::fmt::Write as _;
use std::io::{Cursor, Write};

use chrono::{DateTime, Utc};
use flate2::Compression;
use flate2::write::ZlibEncoder;
use image::codecs::jpeg::JpegEncoder;
use image::{DynamicImage, Rgb, RgbImage};

use super::{Cell, Column, Data, Report, Type, format};
use crate::core::ids;

pub struct Header {
    pub company_name: String,
    pub company_cnpj: String,
    pub logo: Option<Vec<u8>>,
    pub title: String,
    pub filters: String,
    pub generated_at: DateTime<Utc>,
    pub generated_by: Option<String>,
}

// The widths of the glyphs of WinAnsi 32..=255, in 1/1000 of the size (Adobe's AFM)
const HELVETICA: [u16; 224] = [
    278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556,
    556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667,
    611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667,
    667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500,
    222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    0, 556, 0, 222, 556, 333, 1000, 556, 556, 333, 1000, 667, 333, 1000, 0, 611, 0, 0, 222, 222,
    333, 333, 350, 556, 1000, 333, 1000, 500, 333, 944, 0, 500, 667, 0, 333, 556, 556, 556, 556,
    260, 556, 333, 737, 370, 556, 584, 0, 737, 333, 400, 584, 333, 333, 333, 556, 537, 278, 333,
    333, 365, 556, 834, 834, 834, 611, 667, 667, 667, 667, 667, 667, 1000, 722, 667, 667, 667, 667,
    278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667,
    611, 556, 556, 556, 556, 556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278, 556, 556,
    556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500,
];
const HELVETICA_BOLD: [u16; 224] = [
    278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556,
    556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611, 975, 722, 722, 722, 722, 667,
    611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667,
    667, 611, 333, 278, 333, 584, 556, 333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556,
    278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584,
    0, 556, 0, 278, 556, 500, 1000, 556, 556, 333, 1000, 667, 333, 1000, 0, 611, 0, 0, 278, 278,
    500, 500, 350, 556, 1000, 333, 1000, 556, 333, 944, 0, 500, 667, 0, 333, 556, 556, 556, 556,
    280, 556, 333, 737, 370, 556, 584, 0, 737, 333, 400, 584, 333, 333, 333, 611, 556, 278, 333,
    333, 365, 556, 834, 834, 834, 611, 722, 722, 722, 722, 722, 722, 1000, 722, 667, 667, 667, 667,
    278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667,
    611, 556, 556, 556, 556, 556, 556, 889, 556, 556, 556, 556, 556, 278, 278, 278, 278, 611, 611,
    611, 611, 611, 611, 611, 584, 611, 611, 611, 611, 611, 556, 611, 556,
];

// 0x80..=0x9F of WinAnsi; the rest of 0xA0..=0xFF is Latin-1
const HIGH: [(char, u8); 27] = [
    ('€', 0x80),
    ('‚', 0x82),
    ('ƒ', 0x83),
    ('„', 0x84),
    ('…', 0x85),
    ('†', 0x86),
    ('‡', 0x87),
    ('ˆ', 0x88),
    ('‰', 0x89),
    ('Š', 0x8A),
    ('‹', 0x8B),
    ('Œ', 0x8C),
    ('Ž', 0x8E),
    ('‘', 0x91),
    ('’', 0x92),
    ('“', 0x93),
    ('”', 0x94),
    ('•', 0x95),
    ('–', 0x96),
    ('—', 0x97),
    ('˜', 0x98),
    ('™', 0x99),
    ('š', 0x9A),
    ('›', 0x9B),
    ('œ', 0x9C),
    ('ž', 0x9E),
    ('Ÿ', 0x9F),
];

/// The bytes of the text in WinAnsi; what it lacks becomes a near character or "?"
fn encode(text: &str) -> Vec<u8> {
    text.chars()
        .map(|c| match c {
            ' '..='~' => c as u8,
            '\u{A0}' | '\t' | '\n' | '\r' => b' ',
            '\u{AD}' | '−' | '‐' | '‑' => b'-',
            '\u{A1}'..='\u{FF}' => c as u32 as u8,
            _ => HIGH.iter().find(|(h, _)| *h == c).map_or(b'?', |(_, b)| *b),
        })
        .collect()
}

#[derive(Clone, Copy, PartialEq)]
enum Font {
    Regular,
    Bold,
    Italic,
}

impl Font {
    fn name(self) -> &'static str {
        match self {
            Font::Regular => "F1",
            Font::Bold => "F2",
            Font::Italic => "F3",
        }
    }

    fn width(self, text: &str, size: f32) -> f32 {
        let widths = if self == Font::Bold {
            &HELVETICA_BOLD
        } else {
            &HELVETICA
        };
        let units: u32 = encode(text)
            .iter()
            .map(|b| u32::from(widths[usize::from(b.saturating_sub(32))]))
            .sum();
        units as f32 * size / 1000.0
    }
}

const MARGIN: f32 = 24.0;
const SIZE: f32 = 8.0;
const PADDING: f32 = 3.0;
const BLACK: f32 = 0.0;
const DARKEN1: f32 = 0.459;
const DARKEN2: f32 = 0.38;
const LIGHTEN2: f32 = 0.878;
const LIGHTEN3: f32 = 0.933;

fn leading(size: f32) -> f32 {
    size * 1.2
}

/// What a page draws, from the top left corner
enum Op {
    Text {
        x: f32,
        y: f32,
        font: Font,
        size: f32,
        gray: f32,
        text: String,
    },
    Fill {
        x: f32,
        y: f32,
        w: f32,
        h: f32,
        gray: f32,
    },
    Line {
        x1: f32,
        x2: f32,
        y: f32,
        width: f32,
        gray: f32,
    },
    Logo {
        x: f32,
        y: f32,
        w: f32,
        h: f32,
    },
}

/// The lines of a text that fit in the width, breaking at the spaces (or inside a word too
/// long for a line)
fn wrap(text: &str, font: Font, size: f32, width: f32) -> Vec<String> {
    let mut lines = vec![];
    for paragraph in text.split('\n') {
        let mut line = String::new();
        for word in paragraph.split(' ') {
            let candidate = if line.is_empty() {
                word.to_string()
            } else {
                format!("{line} {word}")
            };
            if font.width(&candidate, size) <= width || line.is_empty() && word.is_empty() {
                line = candidate;
                continue;
            }
            if !line.is_empty() {
                lines.push(std::mem::take(&mut line));
            }
            for c in word.chars() {
                let mut next = line.clone();
                next.push(c);
                if !line.is_empty() && font.width(&next, size) > width {
                    lines.push(std::mem::take(&mut line));
                    line.push(c);
                } else {
                    line = next;
                }
            }
        }
        lines.push(line);
    }
    lines
}

/// A run of text in one font, for the paragraphs of mixed fonts (the totals)
struct Run<'a>(Font, &'a str);

// Words of the runs placed in lines: (x, line, font, text)
fn flow(runs: &[Run], size: f32, width: f32) -> (Vec<(f32, usize, Font, String)>, usize) {
    let mut placed = vec![];
    let (mut x, mut line) = (0.0_f32, 0_usize);
    for Run(font, text) in runs {
        for (i, word) in text.split(' ').enumerate() {
            let piece = if i == 0 {
                word.to_string()
            } else {
                format!(" {word}")
            };
            let w = font.width(&piece, size);
            if x > 0.0 && x + w > width {
                line += 1;
                x = 0.0;
                let trimmed = piece.trim_start().to_string();
                let w = font.width(&trimmed, size);
                placed.push((x, line, *font, trimmed));
                x += w;
            } else {
                placed.push((x, line, *font, piece));
                x += w;
            }
        }
    }
    (placed, line + 1)
}

struct Layout<'a> {
    report: &'a Report,
    header: &'a Header,
    columns: &'a [Column],
    width: f32,
    widths: Vec<f32>,
    logo: Option<(f32, f32)>,
    pages: Vec<Vec<Op>>,
    y: f32,
    bottom: f32,
    in_table: bool,
}

impl Layout<'_> {
    fn page(&mut self) {
        let mut ops = vec![];
        let mut x = MARGIN;
        if let Some((w, h)) = self.logo {
            ops.push(Op::Logo {
                x: MARGIN + (56.0 - w) / 2.0,
                y: MARGIN + (40.0 - h) / 2.0,
                w,
                h,
            });
            x += 64.0;
        }
        let width = self.width - x - MARGIN;
        let mut y = MARGIN;
        let mut text = |y: &mut f32, value: &str, font: Font, size: f32, gray: f32| {
            for line in wrap(value, font, size, width) {
                ops.push(Op::Text {
                    x,
                    y: *y,
                    font,
                    size,
                    gray,
                    text: line,
                });
                *y += leading(size);
            }
        };
        text(&mut y, &self.header.company_name, Font::Bold, 11.0, BLACK);
        let cnpj = format!("CNPJ {}", self.header.company_cnpj);
        text(&mut y, &cnpj, Font::Regular, SIZE, DARKEN1);
        y += 4.0;
        text(&mut y, &self.header.title, Font::Bold, 13.0, BLACK);
        if !self.header.filters.is_empty() {
            text(&mut y, &self.header.filters, Font::Regular, SIZE, DARKEN2);
        }
        if self.logo.is_some() {
            y = y.max(MARGIN + 40.0);
        }
        self.pages.push(ops);
        self.y = y + 8.0;
        if self.in_table {
            self.table_header();
        }
    }

    fn ops(&mut self) -> &mut Vec<Op> {
        self.pages.last_mut().expect("a page")
    }

    // Room for the height, else a new page
    fn room(&mut self, height: f32) {
        if self.y + height > self.bottom {
            self.page();
        }
    }

    fn cell_x(&self, index: usize) -> f32 {
        MARGIN + self.widths[..index].iter().sum::<f32>()
    }

    // A row of cells: the lines of each, aligned to the right unless text
    fn cells(
        &mut self,
        values: &[(String, Font)],
        border: Option<(f32, f32, bool)>,
        fill: Option<f32>,
    ) {
        let wrapped: Vec<Vec<String>> = values
            .iter()
            .enumerate()
            .map(|(i, (text, font))| wrap(text, *font, SIZE, self.widths[i] - 2.0 * PADDING))
            .collect();
        let lines = wrapped.iter().map(Vec::len).max().unwrap_or(1).max(1);
        let height = lines as f32 * leading(SIZE) + 2.0 * PADDING;
        self.room(height);
        let (top, total) = (self.y, self.widths.iter().sum::<f32>());
        if let Some(gray) = fill {
            self.ops().push(Op::Fill {
                x: MARGIN,
                y: top,
                w: total,
                h: height,
                gray,
            });
        }
        for (i, lines) in wrapped.into_iter().enumerate() {
            let (x, w, font) = (self.cell_x(i), self.widths[i], values[i].1);
            let right = self.columns[i].kind != Type::Text;
            for (n, line) in lines.into_iter().enumerate() {
                let tx = if right {
                    x + w - PADDING - font.width(&line, SIZE)
                } else {
                    x + PADDING
                };
                self.ops().push(Op::Text {
                    x: tx,
                    y: top + PADDING + n as f32 * leading(SIZE),
                    font,
                    size: SIZE,
                    gray: BLACK,
                    text: line,
                });
            }
        }
        if let Some((width, gray, above)) = border {
            let y = if above { top } else { top + height };
            self.ops().push(Op::Line {
                x1: MARGIN,
                x2: MARGIN + total,
                y,
                width,
                gray,
            });
        }
        self.y += height;
    }

    fn table_header(&mut self) {
        let labels: Vec<(String, Font)> = self
            .columns
            .iter()
            .map(|c| (c.label.to_string(), Font::Bold))
            .collect();
        self.cells(&labels, None, Some(LIGHTEN3));
    }

    fn group(&mut self, label: &str) {
        let size = 9.0;
        let width = self.widths.iter().sum::<f32>() - 2.0 * PADDING;
        let lines = wrap(label, Font::Bold, size, width);
        let height = 6.0 + 2.0 * PADDING + lines.len() as f32 * leading(size);
        // Not alone at the bottom of a page
        self.room(height + leading(SIZE) + 2.0 * PADDING);
        let top = self.y + 6.0 + PADDING;
        for (n, line) in lines.into_iter().enumerate() {
            self.ops().push(Op::Text {
                x: MARGIN + PADDING,
                y: top + n as f32 * leading(size),
                font: Font::Bold,
                size,
                gray: BLACK,
                text: line,
            });
        }
        self.y += height;
    }

    fn subtotal(&mut self, sums: &[Option<rust_decimal::Decimal>]) {
        let values: Vec<(String, Font)> = self
            .columns
            .iter()
            .enumerate()
            .map(|(i, column)| {
                let text = match sums[i] {
                    Some(sum) if column.sum => format(&Cell::Decimal(sum), column.kind),
                    _ if i == 0 => "Subtotal".to_string(),
                    _ => String::new(),
                };
                (text, Font::Bold)
            })
            .collect();
        self.cells(&values, Some((0.5, BLACK, true)), None);
    }

    fn paragraph(&mut self, runs: &[Run], gap: f32) {
        let width = self.width - 2.0 * MARGIN;
        let (placed, lines) = flow(runs, SIZE, width);
        self.y += gap;
        self.room(lines as f32 * leading(SIZE));
        let top = self.y;
        for (x, line, font, text) in placed {
            self.ops().push(Op::Text {
                x: MARGIN + x,
                y: top + line as f32 * leading(SIZE),
                font,
                size: SIZE,
                gray: BLACK,
                text,
            });
        }
        self.y += lines as f32 * leading(SIZE);
    }
}

/// The logo as a JPEG (on white where it is transparent), and its size in the 56 × 40 box
fn logo(bytes: &[u8]) -> Option<(Vec<u8>, u32, u32, f32, f32)> {
    let source = image::load_from_memory(bytes).ok()?.to_rgba8();
    let (w, h) = source.dimensions();
    if w == 0 || h == 0 {
        return None;
    }
    let mut flat = RgbImage::new(w, h);
    for (x, y, pixel) in source.enumerate_pixels() {
        let [r, g, b, a] = pixel.0;
        let mix = |c: u8| ((u16::from(c) * u16::from(a) + 255 * (255 - u16::from(a))) / 255) as u8;
        flat.put_pixel(x, y, Rgb([mix(r), mix(g), mix(b)]));
    }
    let mut jpeg = Cursor::new(vec![]);
    JpegEncoder::new_with_quality(&mut jpeg, 85)
        .encode_image(&DynamicImage::ImageRgb8(flat))
        .ok()?;
    let fit = (56.0 / w as f32).min(40.0 / h as f32);
    Some((jpeg.into_inner(), w, h, w as f32 * fit, h as f32 * fit))
}

fn string(text: &str) -> String {
    let mut out = String::from("(");
    for b in encode(text) {
        match b {
            b'(' | b')' | b'\\' => {
                out.push('\\');
                out.push(b as char);
            }
            32..=126 => out.push(b as char),
            _ => {
                let _ = write!(out, "\\{b:03o}");
            }
        }
    }
    out.push(')');
    out
}

// A text string of the document information, in UTF-16BE
fn info(text: &str) -> String {
    let mut out = String::from("<FEFF");
    for unit in text.encode_utf16() {
        let _ = write!(out, "{unit:04X}");
    }
    out.push('>');
    out
}

fn deflate(bytes: &[u8]) -> Vec<u8> {
    let mut encoder = ZlibEncoder::new(vec![], Compression::default());
    encoder.write_all(bytes).expect("in memory");
    encoder.finish().expect("in memory")
}

fn n(value: f32) -> String {
    let text = format!("{value:.2}");
    text.trim_end_matches('0').trim_end_matches('.').to_string()
}

pub fn render(report: &Report, data: &Data, totals: &[(String, Cell)], header: &Header) -> Vec<u8> {
    let (width, height) = if report.landscape {
        (841.89, 595.28)
    } else {
        (595.28, 841.89)
    };
    let columns = &data.columns;
    let units: f32 = columns
        .iter()
        .map(|c| if c.kind == Type::Text { 2.0 } else { 1.0 })
        .sum();
    let widths = columns
        .iter()
        .map(|c| (width - 2.0 * MARGIN) * if c.kind == Type::Text { 2.0 } else { 1.0 } / units)
        .collect();
    let picture = header.logo.as_deref().and_then(logo);
    let mut layout = Layout {
        report,
        header,
        columns,
        width,
        widths,
        logo: picture.as_ref().map(|(_, _, _, w, h)| (*w, *h)),
        pages: vec![],
        y: 0.0,
        bottom: height - MARGIN - leading(SIZE) - 4.0,
        in_table: false,
    };
    layout.page();
    layout.in_table = !columns.is_empty();
    if layout.in_table {
        layout.table_header();
    }
    let mut group: Option<String> = None;
    let mut sums: Vec<Option<rust_decimal::Decimal>> = vec![None; columns.len()];
    let has_sums = columns.iter().any(|c| c.sum);
    for row in &data.rows {
        if layout.report.group.is_some()
            && let Cell::Text(current) = row.get("group")
            && group.as_deref() != Some(current.as_str())
        {
            if group.is_some() && has_sums {
                layout.subtotal(&sums);
            }
            group = Some(current.clone());
            sums = vec![None; columns.len()];
            layout.group(current);
        }
        let mut values = vec![];
        for (i, column) in columns.iter().enumerate() {
            let value = row.get(column.key);
            if column.sum
                && let Some(number) = value.number()
            {
                sums[i] = Some(sums[i].unwrap_or_default() + number);
            }
            values.push((format(value, column.kind), Font::Regular));
        }
        layout.cells(&values, Some((0.25, LIGHTEN2, false)), None);
    }
    if group.is_some() && has_sums {
        layout.subtotal(&sums);
    }
    layout.in_table = false;
    let count = totals
        .iter()
        .find(|(k, _)| k == "count")
        .map_or(0, |(_, c)| {
            c.number().unwrap_or_default().try_into().unwrap_or(0)
        });
    let total = format!("Total ({count})");
    let mut texts = vec![];
    for column in columns.iter().filter(|c| c.sum) {
        let value = totals
            .iter()
            .find(|(k, _)| k == column.key)
            .map_or(Cell::Null, |(_, c)| c.clone());
        texts.push(format!(
            "   ·   {}: {}",
            column.label,
            format(&value, column.kind)
        ));
    }
    let mut runs = vec![Run(Font::Bold, &total)];
    runs.extend(texts.iter().map(|t| Run(Font::Regular, t)));
    layout.paragraph(&runs, 6.0);
    if data.rows.is_empty() {
        layout.paragraph(
            &[Run(
                Font::Italic,
                "Nenhum registro encontrado para os filtros informados.",
            )],
            6.0,
        );
    }
    for note in &data.notes {
        layout.paragraph(&[Run(Font::Regular, note)], 2.0);
    }
    let generated = format!(
        "Emitido em {}{}",
        ids::local(header.generated_at).format("%d/%m/%Y %H:%M"),
        header
            .generated_by
            .as_ref()
            .map_or(String::new(), |by| format!(" por {by}"))
    );
    let pages = layout.pages.len();
    for (i, ops) in layout.pages.iter_mut().enumerate() {
        let y = height - MARGIN - leading(SIZE);
        ops.push(Op::Text {
            x: MARGIN,
            y,
            font: Font::Regular,
            size: SIZE,
            gray: DARKEN1,
            text: generated.clone(),
        });
        let page = format!("Página {} de {pages}", i + 1);
        ops.push(Op::Text {
            x: width - MARGIN - Font::Regular.width(&page, SIZE),
            y,
            font: Font::Regular,
            size: SIZE,
            gray: BLACK,
            text: page,
        });
    }
    write(
        &layout.pages,
        width,
        height,
        picture.map(|(jpeg, w, h, _, _)| (jpeg, w, h)),
        header,
    )
}

fn content(ops: &[Op], height: f32) -> Vec<u8> {
    let mut out = String::new();
    for op in ops {
        match op {
            Op::Text {
                x,
                y,
                font,
                size,
                gray,
                text,
            } => {
                // The baseline below the top of the line
                let base = height - y - size * 0.95;
                let _ = writeln!(
                    out,
                    "BT {} g /{} {} Tf {} {} Td {} Tj ET",
                    n(*gray),
                    font.name(),
                    n(*size),
                    n(*x),
                    n(base),
                    string(text)
                );
            }
            Op::Fill { x, y, w, h, gray } => {
                let _ = writeln!(
                    out,
                    "{} g {} {} {} {} re f",
                    n(*gray),
                    n(*x),
                    n(height - y - h),
                    n(*w),
                    n(*h)
                );
            }
            Op::Line {
                x1,
                x2,
                y,
                width,
                gray,
            } => {
                let _ = writeln!(
                    out,
                    "{} G {} w {} {} m {} {} l S",
                    n(*gray),
                    n(*width),
                    n(*x1),
                    n(height - y),
                    n(*x2),
                    n(height - y)
                );
            }
            Op::Logo { x, y, w, h } => {
                let _ = writeln!(
                    out,
                    "q {} 0 0 {} {} {} cm /Im1 Do Q",
                    n(*w),
                    n(*h),
                    n(*x),
                    n(height - y - h)
                );
            }
        }
    }
    out.into_bytes()
}

fn write(
    pages: &[Vec<Op>],
    width: f32,
    height: f32,
    logo: Option<(Vec<u8>, u32, u32)>,
    header: &Header,
) -> Vec<u8> {
    let mut pdf: Vec<u8> = b"%PDF-1.4\n%\xE2\xE3\xCF\xD3\n".to_vec();
    let mut offsets = vec![];
    let mut object = |pdf: &mut Vec<u8>, body: &[u8]| {
        offsets.push(pdf.len());
        let id = offsets.len();
        pdf.extend_from_slice(format!("{id} 0 obj\n").as_bytes());
        pdf.extend_from_slice(body);
        pdf.extend_from_slice(b"\nendobj\n");
    };
    // 1 catalog, 2 pages, 3-5 fonts, 6 information, 7 logo, then each page and its content
    let first = 8;
    let kids: Vec<String> = (0..pages.len())
        .map(|i| format!("{} 0 R", first + 2 * i))
        .collect();
    object(&mut pdf, b"<< /Type /Catalog /Pages 2 0 R >>");
    object(
        &mut pdf,
        format!(
            "<< /Type /Pages /Kids [{}] /Count {} >>",
            kids.join(" "),
            pages.len()
        )
        .as_bytes(),
    );
    for font in ["Helvetica", "Helvetica-Bold", "Helvetica-Oblique"] {
        object(
            &mut pdf,
            format!(
                "<< /Type /Font /Subtype /Type1 /BaseFont /{font} /Encoding /WinAnsiEncoding >>"
            )
            .as_bytes(),
        );
    }
    object(
        &mut pdf,
        format!(
            "<< /Title {} /Author {} /Creator (ERP) /Producer (decisao) >>",
            info(&header.title),
            info(&header.company_name)
        )
        .as_bytes(),
    );
    let has_logo = logo.is_some();
    match logo {
        Some((jpeg, w, h)) => {
            let mut body = format!(
                "<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {} >>\nstream\n",
                jpeg.len()
            )
            .into_bytes();
            body.extend_from_slice(&jpeg);
            body.extend_from_slice(b"\nendstream");
            object(&mut pdf, &body);
        }
        None => object(&mut pdf, b"null"),
    }
    let xobject = if has_logo {
        " /XObject << /Im1 7 0 R >>"
    } else {
        ""
    };
    for (i, ops) in pages.iter().enumerate() {
        object(
            &mut pdf,
            format!(
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {} {}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >>{xobject} >> /Contents {} 0 R >>",
                n(width),
                n(height),
                first + 2 * i + 1
            )
            .as_bytes(),
        );
        let stream = deflate(&content(ops, height));
        let mut body = format!(
            "<< /Length {} /Filter /FlateDecode >>\nstream\n",
            stream.len()
        )
        .into_bytes();
        body.extend_from_slice(&stream);
        body.extend_from_slice(b"\nendstream");
        object(&mut pdf, &body);
    }
    let xref = pdf.len();
    let mut table = format!("xref\n0 {}\n0000000000 65535 f \n", offsets.len() + 1);
    for offset in &offsets {
        let _ = writeln!(table, "{offset:010} 00000 n ");
    }
    let _ = write!(
        table,
        "trailer\n<< /Size {} /Root 1 0 R /Info 6 0 R >>\nstartxref\n{xref}\n%%EOF\n",
        offsets.len() + 1
    );
    pdf.extend_from_slice(table.as_bytes());
    pdf
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn text_is_encoded_in_win_ansi() {
        assert_eq!(
            encode("Ação — R$ 1,50 (−)"),
            b"A\xe7\xe3o \x97 R$ 1,50 (-)".to_vec()
        );
        assert_eq!(string("a(b)\\ é"), "(a\\(b\\)\\\\ \\351)");
        assert!((Font::Regular.width("Total", 10.0) - 22.23).abs() < 0.01);
    }

    #[test]
    fn long_text_wraps() {
        let lines = wrap("Capa de silicone transparente", Font::Regular, 8.0, 50.0);
        assert!(lines.len() > 1);
        assert!(lines.iter().all(|l| Font::Regular.width(l, 8.0) <= 50.0));
        assert_eq!(wrap("", Font::Regular, 8.0, 50.0), vec![String::new()]);
    }

    // Every report of the catalog renders, with many rows and without any
    #[test]
    fn each_report_renders_with_rows_and_without() {
        use super::super::{Row, all, totals_of};
        use rust_decimal::Decimal;
        let header = Header {
            company_name: "Loja Exemplo".into(),
            company_cnpj: "12.345.678/0001-95".into(),
            logo: None,
            title: "Exemplo".into(),
            filters: "Período: 01/07/2026 a 30/09/2026".into(),
            generated_at: Utc::now(),
            generated_by: Some("Maria Souza".into()),
        };
        for report in all() {
            let rows: Vec<Row> = (0..60)
                .map(|i| {
                    let mut row = Row::default();
                    row.set("group", format!("Grupo {}", i / 20));
                    for column in report.columns {
                        let value = match column.kind {
                            Type::Money => Cell::Decimal(Decimal::new(123_450 + i * 100, 2)),
                            Type::Quantity => Cell::Decimal(Decimal::new(125, 1)),
                            Type::Percent => Cell::Decimal(Decimal::new(3333, 2)),
                            Type::Integer => Cell::Int(i),
                            Type::Date => Cell::Date(
                                chrono::NaiveDate::from_ymd_opt(2026, 7, 1).unwrap()
                                    + chrono::Days::new(i as u64),
                            ),
                            Type::DateTime => Cell::Instant(Utc::now()),
                            Type::Text => Cell::Text(format!("Texto com acentuação {i}")),
                        };
                        row.set(column.key, value);
                    }
                    row
                })
                .collect();
            for data in [
                Data {
                    columns: report.columns.to_vec(),
                    rows: rows.clone(),
                    notes: vec!["Nota de exemplo".into()],
                },
                Data::new(report.columns.to_vec(), vec![]),
            ] {
                let pdf = render(report, &data, &totals_of(&data), &header);
                assert!(pdf.starts_with(b"%PDF-"), "{}", report.id);
                assert!(pdf.ends_with(b"%%EOF\n"), "{}", report.id);
            }
        }
    }
}
