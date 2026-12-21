package reports

// The PDF of a report (02 §17): the header (logo, company, title, filters) on every page,
// the table of the visible columns with group subtotals and the totals, the notes, and the
// footer (when and by whom, pages). A4, margins of 24 pt, 8 pt in the body. The text is in
// the standard Helvetica of every reader (WinAnsi), so nothing needs to be embedded and the
// accents of Portuguese are kept.

import (
	"bytes"
	"compress/zlib"
	"fmt"
	"image"
	"image/color"
	"image/jpeg"
	_ "image/png"
	"math"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode/utf16"

	"github.com/shopspring/decimal"
	_ "golang.org/x/image/webp"
)

type Header struct {
	CompanyName, CompanyCNPJ string
	Logo                     []byte
	Title, Filters           string
	GeneratedAt              time.Time
	GeneratedBy              *string
}

// The widths of the glyphs of WinAnsi 32..=255, in 1/1000 of the size (Adobe's AFM)
var helvetica = [224]uint16{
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
}

var helveticaBold = [224]uint16{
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
}

// 0x80..=0x9F of WinAnsi; the rest of 0xA0..=0xFF is Latin-1
var high = map[rune]byte{
	'€': 0x80, '‚': 0x82, 'ƒ': 0x83, '„': 0x84, '…': 0x85, '†': 0x86, '‡': 0x87, 'ˆ': 0x88, '‰': 0x89,
	'Š': 0x8A, '‹': 0x8B, 'Œ': 0x8C, 'Ž': 0x8E, '‘': 0x91, '’': 0x92, '“': 0x93, '”': 0x94, '•': 0x95,
	'–': 0x96, '—': 0x97, '˜': 0x98, '™': 0x99, 'š': 0x9A, '›': 0x9B, 'œ': 0x9C, 'ž': 0x9E, 'Ÿ': 0x9F,
}

func encodeRune(c rune) byte {
	switch {
	case c >= ' ' && c <= '~':
		return byte(c)
	case c == ' ' || c == '\t' || c == '\n' || c == '\r':
		return ' '
	case c == '­' || c == '−' || c == '‐' || c == '‑':
		return '-'
	case c >= '¡' && c <= 'ÿ':
		return byte(c)
	default:
		if b, ok := high[c]; ok {
			return b
		}
		return '?'
	}
}

// encode is the bytes of the text in WinAnsi; what it lacks becomes a near character or "?"
func encode(text string) []byte {
	out := make([]byte, 0, len(text))
	for _, c := range text {
		out = append(out, encodeRune(c))
	}
	return out
}

type font int

const (
	regular font = iota
	bold
	italic
)

func (f font) name() string { return [...]string{"F1", "F2", "F3"}[f] }

func (f font) width(text string, size float64) float64 {
	widths := &helvetica
	if f == bold {
		widths = &helveticaBold
	}
	units := 0
	for _, c := range text {
		b := encodeRune(c)
		if b < 32 {
			b = 32
		}
		units += int(widths[b-32])
	}
	return float64(units) * size / 1000
}

const (
	margin   = 24.0
	size     = 8.0
	padding  = 3.0
	black    = 0.0
	darken1  = 0.459
	darken2  = 0.38
	lighten2 = 0.878
	lighten3 = 0.933
)

func leading(size float64) float64 { return size * 1.2 }

type opKind int

const (
	opText opKind = iota
	opFill
	opLine
	opLogo
)

// op is what a page draws, from the top left corner
type op struct {
	kind              opKind
	x, y, w, h, x2    float64
	font              font
	size, gray, width float64
	text              string
}

// wrap is the lines of a text that fit in the width, breaking at the spaces (or inside a
// word too long for a line)
func wrap(text string, f font, size, width float64) []string {
	// Nearly every cell of a table: one line that fits, measured once (the loop below measures
	// the line again at every word, and drops the spaces at its start)
	if !strings.HasPrefix(text, " ") && !strings.Contains(text, "\n") && f.width(text, size) <= width {
		return []string{text}
	}
	var lines []string
	for _, paragraph := range strings.Split(text, "\n") {
		line := ""
		for _, word := range strings.Split(paragraph, " ") {
			candidate := word
			if line != "" {
				candidate = line + " " + word
			}
			if f.width(candidate, size) <= width || line == "" && word == "" {
				line = candidate
				continue
			}
			if line != "" {
				lines = append(lines, line)
				line = ""
			}
			for _, c := range word {
				next := line + string(c)
				if line != "" && f.width(next, size) > width {
					lines = append(lines, line)
					line = string(c)
				} else {
					line = next
				}
			}
		}
		lines = append(lines, line)
	}
	return lines
}

// run is a run of text in one font, for the paragraphs of mixed fonts (the totals)
type run struct {
	font font
	text string
}

type placed struct {
	x    float64
	line int
	font font
	text string
}

func flow(runs []run, size, width float64) ([]placed, int) {
	var out []placed
	x, line := 0.0, 0
	for _, r := range runs {
		for i, word := range strings.Split(r.text, " ") {
			piece := word
			if i > 0 {
				piece = " " + word
			}
			w := r.font.width(piece, size)
			if x > 0 && x+w > width {
				line++
				x = 0
				trimmed := strings.TrimLeft(piece, " ")
				out = append(out, placed{x, line, r.font, trimmed})
				x += r.font.width(trimmed, size)
			} else {
				out = append(out, placed{x, line, r.font, piece})
				x += w
			}
		}
	}
	return out, line + 1
}

type layout struct {
	report  *Report
	header  *Header
	columns []Column
	width   float64
	widths  []float64
	logo    *[2]float64
	pages   [][]op
	y       float64
	bottom  float64
	inTable bool
}

func (l *layout) page() {
	var ops []op
	x := margin
	if l.logo != nil {
		w, h := l.logo[0], l.logo[1]
		ops = append(ops, op{kind: opLogo, x: margin + (56-w)/2, y: margin + (40-h)/2, w: w, h: h})
		x += 64
	}
	width := l.width - x - margin
	y := margin
	text := func(value string, f font, size, gray float64) {
		for _, line := range wrap(value, f, size, width) {
			ops = append(ops, op{kind: opText, x: x, y: y, font: f, size: size, gray: gray, text: line})
			y += leading(size)
		}
	}
	text(l.header.CompanyName, bold, 11, black)
	text("CNPJ "+l.header.CompanyCNPJ, regular, size, darken1)
	y += 4
	text(l.header.Title, bold, 13, black)
	if l.header.Filters != "" {
		text(l.header.Filters, regular, size, darken2)
	}
	if l.logo != nil {
		y = math.Max(y, margin+40)
	}
	l.pages = append(l.pages, ops)
	l.y = y + 8
	if l.inTable {
		l.tableHeader()
	}
}

func (l *layout) push(o op) { l.pages[len(l.pages)-1] = append(l.pages[len(l.pages)-1], o) }

// room is room for the height, else a new page
func (l *layout) room(height float64) {
	if l.y+height > l.bottom {
		l.page()
	}
}

func (l *layout) cellX(index int) float64 {
	x := margin
	for _, w := range l.widths[:index] {
		x += w
	}
	return x
}

func (l *layout) total() float64 {
	t := 0.0
	for _, w := range l.widths {
		t += w
	}
	return t
}

type cell struct {
	text string
	font font
}

type border struct {
	width, gray float64
	above       bool
}

// cells is a row of cells: the lines of each, aligned to the right unless text
func (l *layout) cells(values []cell, line *border, fill *float64) {
	wrapped := make([][]string, len(values))
	lines := 1
	for i, v := range values {
		wrapped[i] = wrap(v.text, v.font, size, l.widths[i]-2*padding)
		lines = max(lines, len(wrapped[i]))
	}
	height := float64(lines)*leading(size) + 2*padding
	l.room(height)
	top, total := l.y, l.total()
	if fill != nil {
		l.push(op{kind: opFill, x: margin, y: top, w: total, h: height, gray: *fill})
	}
	for i, texts := range wrapped {
		x, w, f := l.cellX(i), l.widths[i], values[i].font
		right := l.columns[i].Kind != Text
		for n, text := range texts {
			tx := x + padding
			if right {
				tx = x + w - padding - f.width(text, size)
			}
			l.push(op{kind: opText, x: tx, y: top + padding + float64(n)*leading(size), font: f, size: size, gray: black, text: text})
		}
	}
	if line != nil {
		y := top + height
		if line.above {
			y = top
		}
		l.push(op{kind: opLine, x: margin, x2: margin + total, y: y, width: line.width, gray: line.gray})
	}
	l.y += height
}

func (l *layout) tableHeader() {
	labels := make([]cell, len(l.columns))
	for i, c := range l.columns {
		labels[i] = cell{c.Label, bold}
	}
	gray := lighten3
	l.cells(labels, nil, &gray)
}

func (l *layout) group(label string) {
	size := 9.0
	lines := wrap(label, bold, size, l.total()-2*padding)
	height := 6 + 2*padding + float64(len(lines))*leading(size)
	// Not alone at the bottom of a page
	l.room(height + leading(8) + 2*padding)
	top := l.y + 6 + padding
	for n, line := range lines {
		l.push(op{kind: opText, x: margin + padding, y: top + float64(n)*leading(size), font: bold, size: size, gray: black, text: line})
	}
	l.y += height
}

func (l *layout) subtotal(sums []*decimal.Decimal) {
	values := make([]cell, len(l.columns))
	for i, column := range l.columns {
		text := ""
		switch {
		case sums[i] != nil && column.Sum:
			text = Format(*sums[i], column.Kind)
		case i == 0:
			text = "Subtotal"
		}
		values[i] = cell{text, bold}
	}
	l.cells(values, &border{0.5, black, true}, nil)
}

func (l *layout) paragraph(runs []run, gap float64) {
	words, lines := flow(runs, size, l.width-2*margin)
	l.y += gap
	l.room(float64(lines) * leading(size))
	top := l.y
	for _, p := range words {
		l.push(op{kind: opText, x: margin + p.x, y: top + float64(p.line)*leading(size), font: p.font, size: size, gray: black, text: p.text})
	}
	l.y += float64(lines) * leading(size)
}

type picture struct {
	jpeg          []byte
	pixelsW, pixH int
	w, h          float64
}

// logoOf is the logo as a JPEG (on white where it is transparent), and its size in the
// 56 × 40 box
func logoOf(data []byte) *picture {
	source, _, err := image.Decode(bytes.NewReader(data))
	if err != nil {
		return nil
	}
	bounds := source.Bounds()
	w, h := bounds.Dx(), bounds.Dy()
	if w == 0 || h == 0 {
		return nil
	}
	flat := image.NewRGBA(image.Rect(0, 0, w, h))
	for y := 0; y < h; y++ {
		for x := 0; x < w; x++ {
			c := color.NRGBAModel.Convert(source.At(bounds.Min.X+x, bounds.Min.Y+y)).(color.NRGBA)
			mix := func(v uint8) uint8 { return uint8((uint16(v)*uint16(c.A) + 255*(255-uint16(c.A))) / 255) }
			flat.Set(x, y, color.RGBA{mix(c.R), mix(c.G), mix(c.B), 255})
		}
	}
	var out bytes.Buffer
	if err := jpeg.Encode(&out, flat, &jpeg.Options{Quality: 85}); err != nil {
		return nil
	}
	fit := math.Min(56/float64(w), 40/float64(h))
	return &picture{out.Bytes(), w, h, float64(w) * fit, float64(h) * fit}
}

func pdfString(text string) string {
	var out strings.Builder
	out.WriteByte('(')
	for _, b := range encode(text) {
		switch {
		case b == '(' || b == ')' || b == '\\':
			out.WriteByte('\\')
			out.WriteByte(b)
		case b >= 32 && b <= 126:
			out.WriteByte(b)
		default:
			fmt.Fprintf(&out, "\\%03o", b)
		}
	}
	out.WriteByte(')')
	return out.String()
}

// info is a text string of the document information, in UTF-16BE
func info(text string) string {
	var out strings.Builder
	out.WriteString("<FEFF")
	for _, unit := range utf16.Encode([]rune(text)) {
		fmt.Fprintf(&out, "%04X", unit)
	}
	out.WriteByte('>')
	return out.String()
}

var zlibPool = sync.Pool{
	New: func() any { return zlib.NewWriter(nil) },
}

func deflate(data []byte) []byte {
	var out bytes.Buffer
	w := zlibPool.Get().(*zlib.Writer)
	w.Reset(&out)
	w.Write(data)
	w.Close()
	zlibPool.Put(w)
	return out.Bytes()
}

func n(value float64) string {
	text := strconv.FormatFloat(value, 'f', 2, 64)
	text = strings.TrimRight(text, "0")
	text = strings.TrimSuffix(text, ".")
	if text == "-0" {
		return "0"
	}
	return text
}

// Render is the PDF of the data of the report
func Render(report *Report, data *Data, totals []Total, header *Header) []byte {
	width, height := 595.28, 841.89
	if report.Landscape {
		width, height = 841.89, 595.28
	}
	columns := data.Columns
	units := 0.0
	for _, c := range columns {
		if c.Kind == Text {
			units += 2
		} else {
			units++
		}
	}
	widths := make([]float64, len(columns))
	for i, c := range columns {
		weight := 1.0
		if c.Kind == Text {
			weight = 2
		}
		widths[i] = (width - 2*margin) * weight / units
	}
	var logo *picture
	if header.Logo != nil {
		logo = logoOf(header.Logo)
	}
	l := &layout{report: report, header: header, columns: columns, width: width, widths: widths,
		bottom: height - margin - leading(size) - 4}
	if logo != nil {
		l.logo = &[2]float64{logo.w, logo.h}
	}
	l.page()
	l.inTable = len(columns) > 0
	if l.inTable {
		l.tableHeader()
	}
	var group *string
	sums := make([]*decimal.Decimal, len(columns))
	hasSums := false
	for _, c := range columns {
		hasSums = hasSums || c.Sum
	}
	for _, row := range data.Rows {
		if current, ok := row.Get("group").(string); report.Group != "" && ok && (group == nil || *group != current) {
			if group != nil && hasSums {
				l.subtotal(sums)
			}
			g := current
			group = &g
			sums = make([]*decimal.Decimal, len(columns))
			l.group(current)
		}
		values := make([]cell, len(columns))
		for i, column := range columns {
			value := row.Get(column.Key)
			if number, ok := Number(value); column.Sum && ok {
				sum := number
				if sums[i] != nil {
					sum = sums[i].Add(number)
				}
				sums[i] = &sum
			}
			values[i] = cell{FormatCell(value, column.Kind), regular}
		}
		l.cells(values, &border{0.25, lighten2, false}, nil)
	}
	if group != nil && hasSums {
		l.subtotal(sums)
	}
	l.inTable = false
	count := int64(0)
	for _, t := range totals {
		if t.Key == "count" {
			if c, ok := t.Value.(int64); ok {
				count = c
			}
		}
	}
	runs := []run{{bold, fmt.Sprintf("Total (%d)", count)}}
	for _, column := range columns {
		if !column.Sum {
			continue
		}
		var value any
		for _, t := range totals {
			if t.Key == column.Key {
				value = t.Value
			}
		}
		runs = append(runs, run{regular, fmt.Sprintf("   ·   %s: %s", column.Label, FormatCell(value, column.Kind))})
	}
	l.paragraph(runs, 6)
	if len(data.Rows) == 0 {
		l.paragraph([]run{{italic, "Nenhum registro encontrado para os filtros informados."}}, 6)
	}
	for _, note := range data.Notes {
		l.paragraph([]run{{regular, note}}, 2)
	}
	generated := "Emitido em " + header.GeneratedAt.In(saoPaulo).Format("02/01/2006 15:04")
	if header.GeneratedBy != nil {
		generated += " por " + *header.GeneratedBy
	}
	pages := len(l.pages)
	for i := range l.pages {
		y := height - margin - leading(size)
		page := fmt.Sprintf("Página %d de %d", i+1, pages)
		l.pages[i] = append(l.pages[i],
			op{kind: opText, x: margin, y: y, font: regular, size: size, gray: darken1, text: generated},
			op{kind: opText, x: width - margin - regular.width(page, size), y: y, font: regular, size: size, gray: black, text: page})
	}
	return write(l.pages, width, height, logo, header)
}

func content(ops []op, height float64) []byte {
	var out strings.Builder
	for _, o := range ops {
		switch o.kind {
		case opText:
			// The baseline below the top of the line
			base := height - o.y - o.size*0.95
			fmt.Fprintf(&out, "BT %s g /%s %s Tf %s %s Td %s Tj ET\n", n(o.gray), o.font.name(), n(o.size), n(o.x), n(base), pdfString(o.text))
		case opFill:
			fmt.Fprintf(&out, "%s g %s %s %s %s re f\n", n(o.gray), n(o.x), n(height-o.y-o.h), n(o.w), n(o.h))
		case opLine:
			fmt.Fprintf(&out, "%s G %s w %s %s m %s %s l S\n", n(o.gray), n(o.width), n(o.x), n(height-o.y), n(o.x2), n(height-o.y))
		case opLogo:
			fmt.Fprintf(&out, "q %s 0 0 %s %s %s cm /Im1 Do Q\n", n(o.w), n(o.h), n(o.x), n(height-o.y-o.h))
		}
	}
	return []byte(out.String())
}

func write(pages [][]op, width, height float64, logo *picture, header *Header) []byte {
	pdf := []byte("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n")
	var offsets []int
	object := func(body []byte) {
		offsets = append(offsets, len(pdf))
		pdf = append(pdf, fmt.Sprintf("%d 0 obj\n", len(offsets))...)
		pdf = append(pdf, body...)
		pdf = append(pdf, "\nendobj\n"...)
	}
	// 1 catalog, 2 pages, 3-5 fonts, 6 information, 7 logo, then each page and its content
	first := 8
	kids := make([]string, len(pages))
	for i := range pages {
		kids[i] = fmt.Sprintf("%d 0 R", first+2*i)
	}
	object([]byte("<< /Type /Catalog /Pages 2 0 R >>"))
	object([]byte(fmt.Sprintf("<< /Type /Pages /Kids [%s] /Count %d >>", strings.Join(kids, " "), len(pages))))
	for _, f := range []string{"Helvetica", "Helvetica-Bold", "Helvetica-Oblique"} {
		object([]byte(fmt.Sprintf("<< /Type /Font /Subtype /Type1 /BaseFont /%s /Encoding /WinAnsiEncoding >>", f)))
	}
	object([]byte(fmt.Sprintf("<< /Title %s /Author %s /Creator (ERP) /Producer (decisao) >>", info(header.Title), info(header.CompanyName))))
	xobject := ""
	if logo != nil {
		body := []byte(fmt.Sprintf("<< /Type /XObject /Subtype /Image /Width %d /Height %d /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length %d >>\nstream\n",
			logo.pixelsW, logo.pixH, len(logo.jpeg)))
		body = append(body, logo.jpeg...)
		body = append(body, "\nendstream"...)
		object(body)
		xobject = " /XObject << /Im1 7 0 R >>"
	} else {
		object([]byte("null"))
	}
	for i, ops := range pages {
		object([]byte(fmt.Sprintf("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 %s %s] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >>%s >> /Contents %d 0 R >>",
			n(width), n(height), xobject, first+2*i+1)))
		stream := deflate(content(ops, height))
		body := []byte(fmt.Sprintf("<< /Length %d /Filter /FlateDecode >>\nstream\n", len(stream)))
		body = append(body, stream...)
		body = append(body, "\nendstream"...)
		object(body)
	}
	xref := len(pdf)
	var table strings.Builder
	fmt.Fprintf(&table, "xref\n0 %d\n0000000000 65535 f \n", len(offsets)+1)
	for _, offset := range offsets {
		fmt.Fprintf(&table, "%010d 00000 n \n", offset)
	}
	fmt.Fprintf(&table, "trailer\n<< /Size %d /Root 1 0 R /Info 6 0 R >>\nstartxref\n%d\n%%%%EOF\n", len(offsets)+1, xref)
	return append(pdf, table.String()...)
}
