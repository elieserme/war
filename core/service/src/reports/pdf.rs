//! The PDF of a report (02 §17): the header (logo, company, title, filters) on every page,
//! the table of the visible columns with group subtotals and the totals, the notes, and the
//! footer (when and by whom, pages). A4, margins of 24 pt, 8 pt in the body. The text is in
//! the standard Helvetica of every reader (WinAnsi), so nothing is embedded and the accents
//! of Portuguese are kept. pdf-writer writes the file; the layout is ours.

use chrono::FixedOffset;
use pdf_writer::{Content, Filter, Finish, Name, Pdf, Rect, Ref, Str, TextStr};
use rust_decimal::Decimal;

use super::format::{cell, number};
use super::{Cell, Column, Data, Report, Type};
use crate::clock::Instant;

pub struct Header {
    pub company_name: String,
    pub company_cnpj: String,
    pub logo: Option<Vec<u8>>,
    pub title: String,
    pub filters: String,
    pub generated_at: Instant,
    pub generated_by: Option<String>,
}

/// The widths of the glyphs of WinAnsi 32..=255, in 1/1000 of the size (Adobe's AFM)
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

/// 0x80..=0x9F of WinAnsi; the rest of 0xA0..=0xFF is Latin-1
fn high(c: char) -> Option<u8> {
    Some(match c {
        '€' => 0x80, '‚' => 0x82, 'ƒ' => 0x83, '„' => 0x84, '…' => 0x85, '†' => 0x86, '‡' => 0x87, 'ˆ' => 0x88, '‰' => 0x89,
        'Š' => 0x8A, '‹' => 0x8B, 'Œ' => 0x8C, 'Ž' => 0x8E, '‘' => 0x91, '’' => 0x92, '“' => 0x93, '”' => 0x94, '•' => 0x95,
        '–' => 0x96, '—' => 0x97, '˜' => 0x98, '™' => 0x99, 'š' => 0x9A, '›' => 0x9B, 'œ' => 0x9C, 'ž' => 0x9E, 'Ÿ' => 0x9F,
        _ => return None,
    })
}

/// The bytes of the text in WinAnsi; what it lacks becomes a near character or "?"
fn encode(text: &str) -> Vec<u8> {
    text.chars().map(|c| match c {
        ' '..='~' => c as u8,
        '\u{a0}' | '\t' | '\n' | '\r' => b' ',
        '\u{ad}' | '−' | '‐' | '‑' => b'-',
        '¡'..='ÿ' => c as u32 as u8,
        _ => high(c).unwrap_or(b'?'),
    }).collect()
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Font {
    Regular,
    Bold,
    Italic,
}

impl Font {
    fn name(self) -> Name<'static> {
        Name(match self {
            Font::Regular => b"F1",
            Font::Bold => b"F2",
            Font::Italic => b"F3",
        })
    }

    fn width(self, text: &str, size: f32) -> f32 {
        let widths = if self == Font::Bold { &HELVETICA_BOLD } else { &HELVETICA };
        let units: u32 = encode(text).into_iter().map(|b| widths[(b.max(32) - 32) as usize] as u32).sum();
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
#[derive(Debug, Clone)]
enum Op {
    Text { x: f32, y: f32, font: Font, size: f32, gray: f32, text: String },
    Fill { x: f32, y: f32, w: f32, h: f32, gray: f32 },
    Line { x: f32, x2: f32, y: f32, width: f32, gray: f32 },
    Logo { x: f32, y: f32, w: f32, h: f32 },
}

/// The lines of a text that fit in the width, breaking at the spaces (or inside a word too
/// long for a line)
fn wrap(text: &str, font: Font, size: f32, width: f32) -> Vec<String> {
    let mut lines = Vec::new();
    for paragraph in text.split('\n') {
        let mut line = String::new();
        for word in paragraph.split(' ') {
            let candidate = if line.is_empty() { word.to_string() } else { format!("{line} {word}") };
            if font.width(&candidate, size) <= width || (line.is_empty() && word.is_empty()) {
                line = candidate;
                continue;
            }
            if !line.is_empty() {
                lines.push(std::mem::take(&mut line));
            }
            for c in word.chars() {
                let next = format!("{line}{c}");
                if !line.is_empty() && font.width(&next, size) > width {
                    lines.push(std::mem::replace(&mut line, c.to_string()));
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
struct Run {
    font: Font,
    text: String,
}

struct Placed {
    x: f32,
    line: usize,
    font: Font,
    text: String,
}

fn flow(runs: &[Run], size: f32, width: f32) -> (Vec<Placed>, usize) {
    let mut out = Vec::new();
    let (mut x, mut line) = (0.0, 0);
    for r in runs {
        for (i, word) in r.text.split(' ').enumerate() {
            let piece = if i > 0 { format!(" {word}") } else { word.to_string() };
            let w = r.font.width(&piece, size);
            if x > 0.0 && x + w > width {
                line += 1;
                let trimmed = piece.trim_start_matches(' ').to_string();
                x = r.font.width(&trimmed, size);
                out.push(Placed { x: 0.0, line, font: r.font, text: trimmed });
            } else {
                out.push(Placed { x, line, font: r.font, text: piece });
                x += w;
            }
        }
    }
    (out, line + 1)
}

struct Cellule {
    text: String,
    font: Font,
}

struct Border {
    width: f32,
    gray: f32,
    above: bool,
}

struct Layout<'a> {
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
        let mut ops = Vec::new();
        let mut x = MARGIN;
        if let Some((w, h)) = self.logo {
            ops.push(Op::Logo { x: MARGIN + (56.0 - w) / 2.0, y: MARGIN + (40.0 - h) / 2.0, w, h });
            x += 64.0;
        }
        let width = self.width - x - MARGIN;
        let mut y = MARGIN;
        let text = |ops: &mut Vec<Op>, y: &mut f32, value: &str, font: Font, size: f32, gray: f32| {
            for line in wrap(value, font, size, width) {
                ops.push(Op::Text { x, y: *y, font, size, gray, text: line });
                *y += leading(size);
            }
        };
        text(&mut ops, &mut y, &self.header.company_name, Font::Bold, 11.0, BLACK);
        text(&mut ops, &mut y, &format!("CNPJ {}", self.header.company_cnpj), Font::Regular, SIZE, DARKEN1);
        y += 4.0;
        text(&mut ops, &mut y, &self.header.title, Font::Bold, 13.0, BLACK);
        if !self.header.filters.is_empty() {
            text(&mut ops, &mut y, &self.header.filters, Font::Regular, SIZE, DARKEN2);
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

    fn push(&mut self, op: Op) {
        self.pages.last_mut().expect("page").push(op);
    }

    /// Room for the height, else a new page
    fn room(&mut self, height: f32) {
        if self.y + height > self.bottom {
            self.page();
        }
    }

    fn cell_x(&self, index: usize) -> f32 {
        MARGIN + self.widths[..index].iter().sum::<f32>()
    }

    fn total(&self) -> f32 {
        self.widths.iter().sum()
    }

    /// A row of cells: the lines of each, aligned to the right unless text
    fn cells(&mut self, values: &[Cellule], line: Option<Border>, fill: Option<f32>) {
        let wrapped: Vec<Vec<String>> = values.iter().enumerate()
            .map(|(i, v)| wrap(&v.text, v.font, SIZE, self.widths[i] - 2.0 * PADDING)).collect();
        let lines = wrapped.iter().map(Vec::len).max().unwrap_or(1).max(1);
        let height = lines as f32 * leading(SIZE) + 2.0 * PADDING;
        self.room(height);
        let (top, total) = (self.y, self.total());
        if let Some(gray) = fill {
            self.push(Op::Fill { x: MARGIN, y: top, w: total, h: height, gray });
        }
        for (i, texts) in wrapped.iter().enumerate() {
            let (x, w, font) = (self.cell_x(i), self.widths[i], values[i].font);
            let right = self.columns[i].kind != Type::Text;
            for (n, text) in texts.iter().enumerate() {
                let tx = if right { x + w - PADDING - font.width(text, SIZE) } else { x + PADDING };
                self.push(Op::Text { x: tx, y: top + PADDING + n as f32 * leading(SIZE), font, size: SIZE, gray: BLACK, text: text.clone() });
            }
        }
        if let Some(b) = line {
            let y = if b.above { top } else { top + height };
            self.push(Op::Line { x: MARGIN, x2: MARGIN + total, y, width: b.width, gray: b.gray });
        }
        self.y += height;
    }

    fn table_header(&mut self) {
        let labels: Vec<Cellule> = self.columns.iter().map(|c| Cellule { text: c.label.to_string(), font: Font::Bold }).collect();
        self.cells(&labels, None, Some(LIGHTEN3));
    }

    fn group(&mut self, label: &str) {
        let size = 9.0;
        let lines = wrap(label, Font::Bold, size, self.total() - 2.0 * PADDING);
        let height = 6.0 + 2.0 * PADDING + lines.len() as f32 * leading(size);
        // Not alone at the bottom of a page
        self.room(height + leading(8.0) + 2.0 * PADDING);
        let top = self.y + 6.0 + PADDING;
        for (n, line) in lines.into_iter().enumerate() {
            self.push(Op::Text { x: MARGIN + PADDING, y: top + n as f32 * leading(size), font: Font::Bold, size, gray: BLACK, text: line });
        }
        self.y += height;
    }

    fn subtotal(&mut self, sums: &[Option<Decimal>]) {
        let values: Vec<Cellule> = self.columns.iter().enumerate().map(|(i, column)| {
            let text = match sums[i] {
                Some(s) if column.sum => number(s, column.kind),
                _ if i == 0 => "Subtotal".to_string(),
                _ => String::new(),
            };
            Cellule { text, font: Font::Bold }
        }).collect();
        self.cells(&values, Some(Border { width: 0.5, gray: BLACK, above: true }), None);
    }

    fn paragraph(&mut self, runs: &[Run], gap: f32) {
        let (words, lines) = flow(runs, SIZE, self.width - 2.0 * MARGIN);
        self.y += gap;
        self.room(lines as f32 * leading(SIZE));
        let top = self.y;
        for p in words {
            self.push(Op::Text { x: MARGIN + p.x, y: top + p.line as f32 * leading(SIZE), font: p.font, size: SIZE, gray: BLACK, text: p.text });
        }
        self.y += lines as f32 * leading(SIZE);
    }
}

struct Picture {
    jpeg: Vec<u8>,
    pixels: (u32, u32),
    size: (f32, f32),
}

/// The logo as a JPEG (on white where it is transparent), and its size in the 56 × 40 box
fn logo_of(data: &[u8]) -> Option<Picture> {
    let source = image::load_from_memory(data).ok()?.to_rgba8();
    let (w, h) = source.dimensions();
    if w == 0 || h == 0 {
        return None;
    }
    let flat = image::RgbImage::from_fn(w, h, |x, y| {
        let p = source.get_pixel(x, y).0;
        let mix = |v: u8| ((v as u16 * p[3] as u16 + 255 * (255 - p[3] as u16)) / 255) as u8;
        image::Rgb([mix(p[0]), mix(p[1]), mix(p[2])])
    });
    let mut jpeg = Vec::new();
    image::codecs::jpeg::JpegEncoder::new_with_quality(&mut jpeg, 85).encode_image(&flat).ok()?;
    let fit = (56.0 / w as f32).min(40.0 / h as f32);
    Some(Picture { jpeg, pixels: (w, h), size: (w as f32 * fit, h as f32 * fit) })
}

/// The PDF of the data of the report
pub fn render(report: &Report, data: &Data, totals: &[(&'static str, Cell)], header: &Header) -> Vec<u8> {
    let (width, height) = if report.landscape { (841.89, 595.28) } else { (595.28, 841.89) };
    let columns = &data.columns;
    let weight = |c: &Column| if c.kind == Type::Text { 2.0 } else { 1.0 };
    let units: f32 = columns.iter().map(weight).sum();
    let widths = columns.iter().map(|c| (width - 2.0 * MARGIN) * weight(c) / units).collect();
    let logo = header.logo.as_deref().and_then(logo_of);
    let mut l = Layout { header, columns, width, widths, logo: logo.as_ref().map(|p| p.size), pages: Vec::new(), y: 0.0,
        bottom: height - MARGIN - leading(SIZE) - 4.0, in_table: false };
    l.page();
    l.in_table = !columns.is_empty();
    if l.in_table {
        l.table_header();
    }
    let has_sums = columns.iter().any(|c| c.sum);
    let mut group: Option<String> = None;
    let mut sums: Vec<Option<Decimal>> = vec![None; columns.len()];
    for row in &data.rows {
        if report.group.is_some() && let Cell::Text(current) = row.get("group")
            && group.as_ref() != Some(current) {
                if group.is_some() && has_sums {
                    l.subtotal(&sums);
                }
                group = Some(current.clone());
                sums = vec![None; columns.len()];
                l.group(current);
            }
        let values: Vec<Cellule> = columns.iter().enumerate().map(|(i, column)| {
            let value = row.get(column.key);
            if column.sum && let Some(n) = value.number() {
                sums[i] = Some(sums[i].unwrap_or_default() + n);
            }
            Cellule { text: cell(value, column.kind), font: Font::Regular }
        }).collect();
        l.cells(&values, Some(Border { width: 0.25, gray: LIGHTEN2, above: false }), None);
    }
    if group.is_some() && has_sums {
        l.subtotal(&sums);
    }
    l.in_table = false;
    let total = |key: &str| totals.iter().find(|(k, _)| *k == key).map_or(Cell::Null, |(_, v)| v.clone());
    let count = match total("count") {
        Cell::Int(n) => n,
        _ => 0,
    };
    let mut runs = vec![Run { font: Font::Bold, text: format!("Total ({count})") }];
    for column in columns.iter().filter(|c| c.sum) {
        runs.push(Run { font: Font::Regular, text: format!("   ·   {}: {}", column.label, cell(&total(column.key), column.kind)) });
    }
    l.paragraph(&runs, 6.0);
    if data.rows.is_empty() {
        l.paragraph(&[Run { font: Font::Italic, text: "Nenhum registro encontrado para os filtros informados.".into() }], 6.0);
    }
    for note in &data.notes {
        l.paragraph(&[Run { font: Font::Regular, text: note.clone() }], 2.0);
    }
    let offset = FixedOffset::west_opt(3 * 3600).expect("offset");
    let mut generated = format!("Emitido em {}", header.generated_at.with_timezone(&offset).format("%d/%m/%Y %H:%M"));
    if let Some(by) = &header.generated_by {
        generated.push_str(&format!(" por {by}"));
    }
    let pages = l.pages.len();
    for (i, page) in l.pages.iter_mut().enumerate() {
        let y = height - MARGIN - leading(SIZE);
        let number = format!("Página {} de {pages}", i + 1);
        page.push(Op::Text { x: MARGIN, y, font: Font::Regular, size: SIZE, gray: DARKEN1, text: generated.clone() });
        page.push(Op::Text { x: width - MARGIN - Font::Regular.width(&number, SIZE), y, font: Font::Regular, size: SIZE, gray: BLACK, text: number });
    }
    write(&l.pages, width, height, logo.as_ref(), header)
}

fn content(ops: &[Op], height: f32) -> Vec<u8> {
    let mut c = Content::new();
    for op in ops {
        match op {
            Op::Text { x, y, font, size, gray, text } => {
                // The baseline below the top of the line
                c.begin_text().set_fill_gray(*gray).set_font(font.name(), *size).next_line(*x, height - y - size * 0.95)
                    .show(Str(&encode(text))).end_text();
            }
            Op::Fill { x, y, w, h, gray } => {
                c.set_fill_gray(*gray).rect(*x, height - y - h, *w, *h).fill_nonzero();
            }
            Op::Line { x, x2, y, width, gray } => {
                c.set_stroke_gray(*gray).set_line_width(*width).move_to(*x, height - y).line_to(*x2, height - y).stroke();
            }
            Op::Logo { x, y, w, h } => {
                c.save_state().transform([*w, 0.0, 0.0, *h, *x, height - y - h]).x_object(Name(b"Im1")).restore_state();
            }
        }
    }
    c.finish().into_vec()
}

/// 1 catalog, 2 pages, 3-5 fonts, 6 information, 7 logo, then each page and its content
fn write(pages: &[Vec<Op>], width: f32, height: f32, logo: Option<&Picture>, header: &Header) -> Vec<u8> {
    let mut pdf = Pdf::new();
    pdf.set_version(1, 4);
    let (catalog, tree, info, image) = (Ref::new(1), Ref::new(2), Ref::new(6), Ref::new(7));
    let fonts = [(Ref::new(3), "Helvetica"), (Ref::new(4), "Helvetica-Bold"), (Ref::new(5), "Helvetica-Oblique")];
    let page_ids: Vec<(Ref, Ref)> = (0..pages.len() as i32).map(|i| (Ref::new(8 + 2 * i), Ref::new(9 + 2 * i))).collect();
    pdf.catalog(catalog).pages(tree);
    pdf.pages(tree).kids(page_ids.iter().map(|p| p.0)).count(pages.len() as i32);
    for (id, name) in fonts {
        pdf.type1_font(id).base_font(Name(name.as_bytes())).encoding_predefined(Name(b"WinAnsiEncoding"));
    }
    pdf.document_info(info).title(TextStr(&header.title)).author(TextStr(&header.company_name)).creator(TextStr("ERP"))
        .producer(TextStr("decisao"));
    if let Some(p) = logo {
        let mut x = pdf.image_xobject(image, &p.jpeg);
        x.width(p.pixels.0 as i32).height(p.pixels.1 as i32).bits_per_component(8);
        x.filter(Filter::DctDecode);
        x.color_space().device_rgb();
        x.finish();
    }
    for (ops, (page, contents)) in pages.iter().zip(&page_ids) {
        let mut p = pdf.page(*page);
        p.media_box(Rect::new(0.0, 0.0, width, height)).parent(tree).contents(*contents);
        let mut resources = p.resources();
        resources.fonts().pair(Name(b"F1"), fonts[0].0).pair(Name(b"F2"), fonts[1].0).pair(Name(b"F3"), fonts[2].0);
        if logo.is_some() {
            resources.x_objects().pair(Name(b"Im1"), image);
        }
        resources.finish();
        p.finish();
        let stream = miniz_oxide::deflate::compress_to_vec_zlib(&content(ops, height), 6);
        pdf.stream(*contents, &stream).filter(Filter::FlateDecode);
    }
    pdf.finish()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::reports::{REPORTS, Row, totals_of};

    #[test]
    fn text_is_encoded_in_win_ansi() {
        assert_eq!(encode("Ação — R$ 1,50 (−)"), b"A\xe7\xe3o \x97 R$ 1,50 (-)".to_vec());
        assert!((Font::Regular.width("Total", 10.0) - 22.23).abs() < 0.01);
    }

    #[test]
    fn long_text_wraps() {
        let lines = wrap("Capa de silicone transparente", Font::Regular, 8.0, 50.0);
        assert!(lines.len() >= 2);
        assert!(lines.iter().all(|l| Font::Regular.width(l, 8.0) <= 50.0));
        assert_eq!(wrap("", Font::Regular, 8.0, 50.0), vec![String::new()]);
    }

    /// Every report of the catalog renders, with many rows and without any, with a logo
    #[test]
    fn each_report_renders_with_rows_and_without() {
        let mut png = Vec::new();
        image::RgbaImage::from_pixel(120, 40, image::Rgba([200, 10, 10, 128]))
            .write_with_encoder(image::codecs::png::PngEncoder::new(&mut png)).unwrap();
        let header = Header { company_name: "Loja Exemplo".into(), company_cnpj: "12.345.678/0001-95".into(), logo: Some(png),
            title: "Exemplo".into(), filters: "Período: 01/07/2026 a 30/09/2026".into(), generated_at: crate::clock::now(),
            generated_by: Some("Maria Souza".into()) };
        for report in REPORTS {
            let rows = (0..60).map(|i| {
                let mut r = Row::new().with("group", format!("Grupo {}", i / 20));
                for column in report.columns {
                    let value = match column.kind {
                        Type::Money => Cell::Dec(Decimal::new(123_450 + i * 100, 2)),
                        Type::Quantity => Cell::Dec(Decimal::new(125, 1)),
                        Type::Percent => Cell::Dec(Decimal::new(3333, 2)),
                        Type::Integer => Cell::Int(i),
                        Type::Date => Cell::Date(chrono::NaiveDate::from_ymd_opt(2026, 7, 1).unwrap() + chrono::Duration::days(i)),
                        Type::DateTime => Cell::Instant(crate::clock::now()),
                        Type::Text => Cell::Text(format!("Texto com acentuação {i}")),
                    };
                    r.set(column.key, value);
                }
                r
            }).collect();
            for data in [Data { columns: report.columns.to_vec(), rows, notes: vec!["Nota de exemplo".into()] },
                Data { columns: report.columns.to_vec(), ..Data::default() }] {
                let pdf = render(report, &data, &totals_of(&data), &header);
                assert!(pdf.starts_with(b"%PDF-1.4"), "{}", report.id);
                assert!(String::from_utf8_lossy(&pdf[pdf.len() - 8..]).contains("%%EOF"), "{}", report.id);
            }
        }
    }
}
