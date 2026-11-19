"""
The PDF of a report (docs/02 §17), with reportlab: the header (logo, company, title, filters) on
every page, the table of the visible columns with group subtotals and the totals, the notes, and
the footer (when and by whom, pages). A4, margins of 24 pt, 8 pt in the body. The text is in the
standard Helvetica of every reader (WinAnsi), so nothing needs to be embedded and the accents of
Portuguese are kept.
"""

from __future__ import annotations

import io
import logging
from dataclasses import dataclass
from datetime import datetime
from decimal import Decimal
from xml.sax.saxutils import escape

from reportlab.lib import colors
from reportlab.lib.enums import TA_LEFT, TA_RIGHT
from reportlab.lib.pagesizes import A4, landscape
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.utils import ImageReader, simpleSplit
from reportlab.pdfgen import canvas
from reportlab.platypus import Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle

from reports.base import SAO_PAULO, TEXT, Data, Report, format_cell, number_of

log = logging.getLogger(__name__)

MARGIN = 24
SIZE = 8
PADDING = 3
LOGO_W, LOGO_H = 56, 40
DARKEN1, DARKEN2 = colors.Color(0.3, 0.3, 0.3), colors.Color(0.45, 0.45, 0.45)
LIGHTEN2, LIGHTEN3 = colors.Color(0.8, 0.8, 0.8), colors.Color(0.93, 0.93, 0.93)

# What WinAnsi lacks becomes a near character
NEAR = {"−": "-", "≤": "<=", "≥": ">=", "→": "->", "✓": "v", " ": " "}


def win_ansi(text: str) -> str:
    """The text as Helvetica can draw it: in WinAnsi (cp1252), or a near character, or "?" """
    out = []
    for ch in text:
        ch = NEAR.get(ch, ch)
        try:
            ch.encode("cp1252")
            out.append(ch)
        except UnicodeEncodeError:
            out.append("?")
    return "".join(out)


@dataclass
class Header:
    company_name: str
    company_cnpj: str
    logo: bytes | None
    title: str
    filters: str
    generated_at: datetime
    generated_by: str | None


def style(name: str, font: str = "Helvetica", size: float = SIZE, align=TA_LEFT, color=colors.black):
    return ParagraphStyle(name, fontName=font, fontSize=size, leading=size * 1.2, alignment=align, textColor=color)


CELL = style("cell")
CELL_RIGHT = style("cellRight", align=TA_RIGHT)
BOLD = style("bold", "Helvetica-Bold")
BOLD_RIGHT = style("boldRight", "Helvetica-Bold", align=TA_RIGHT)
GROUP = style("group", "Helvetica-Bold", 9)
PARAGRAPH = style("paragraph")
ITALIC = style("italic", "Helvetica-Oblique")


def para(text: str, s: ParagraphStyle) -> Paragraph:
    return Paragraph(escape(win_ansi(text)), s)


def logo_of(data: bytes | None):
    """The logo and its size in the 56 × 40 box"""
    if not data:
        return None
    try:
        image = ImageReader(io.BytesIO(data))
        w, h = image.getSize()
    except Exception:
        log.warning("Could not read the logo", exc_info=True)
        return None
    scale = min(LOGO_W / w, LOGO_H / h, 1)
    return image, w * scale, h * scale


class Page:
    """The header and the footer of every page; the pages are counted when the document ends"""

    def __init__(self, header: Header, width: float, height: float):
        self.header = header
        self.width, self.height = width, height
        self.logo = logo_of(header.logo)
        self.x = MARGIN + (LOGO_W + 8 if self.logo else 0)
        self.lines = self.layout()
        top = sum(size * 1.2 + gap for _, _, size, _, gap in self.lines)
        if self.logo:
            top = max(top, LOGO_H)
        self.top = top + 8

    def layout(self):
        """(text, font, size, gray, gap before) of each line of the header"""
        h = self.header
        width = self.width - self.x - MARGIN
        lines = []
        for text, font, size, color, gap in (
            (h.company_name, "Helvetica-Bold", 11, colors.black, 0),
            ("CNPJ " + h.company_cnpj, "Helvetica", SIZE, DARKEN1, 0),
            (h.title, "Helvetica-Bold", 13, colors.black, 4),
            (h.filters, "Helvetica", SIZE, DARKEN2, 0),
        ):
            for n, line in enumerate(simpleSplit(win_ansi(text), font, size, width) if text else []):
                lines.append((line, font, size, color, gap if n == 0 else 0))
        return lines

    def draw(self, c: canvas.Canvas, _document=None) -> None:
        c.saveState()
        if self.logo:
            image, w, h = self.logo
            x = MARGIN + (LOGO_W - w) / 2
            y = self.height - MARGIN - (LOGO_H + h) / 2
            c.drawImage(image, x, y, w, h, mask="auto")
        y = self.height - MARGIN
        for text, font, size, color, gap in self.lines:
            y -= gap + size
            c.setFont(font, size)
            c.setFillColor(color)
            c.drawString(self.x, y, text)
            y -= size * 0.2
        c.restoreState()

    def footer(self, c: canvas.Canvas, number: int, pages: int) -> None:
        h = self.header
        generated = "Emitido em " + h.generated_at.astimezone(SAO_PAULO).strftime("%d/%m/%Y %H:%M")
        if h.generated_by:
            generated += " por " + h.generated_by
        c.saveState()
        c.setFont("Helvetica", SIZE)
        c.setFillColor(DARKEN1)
        c.drawString(MARGIN, MARGIN, win_ansi(generated))
        c.setFillColor(colors.black)
        c.drawRightString(self.width - MARGIN, MARGIN, f"Página {number} de {pages}")
        c.restoreState()


def numbered(page: Page):
    """A canvas that keeps the pages until the end, to print "Página n de N" on each"""

    class Numbered(canvas.Canvas):
        def __init__(self, *args, **kwargs):
            super().__init__(*args, **kwargs)
            self._numbered: list[dict] = []

        def showPage(self):  # noqa: N802
            self._numbered.append(dict(self.__dict__))
            self._startPage()

        def save(self):
            total = len(self._numbered)
            for n, state in enumerate(self._numbered, 1):
                self.__dict__.update(state)
                page.footer(self, n, total)
                super().showPage()
            super().save()

    return Numbered


def render(report: Report, data: Data, totals: list, header: Header) -> bytes:
    """The PDF of the data of the report"""
    size = landscape(A4) if report.landscape else A4
    width, height = size
    page = Page(header, width, height)
    columns = data.columns
    units = sum(2 if c.kind == TEXT else 1 for c in columns) or 1
    table_width = width - 2 * MARGIN
    widths = [table_width * (2 if c.kind == TEXT else 1) / units for c in columns]
    out = io.BytesIO()
    document = SimpleDocTemplate(
        out,
        pagesize=size,
        leftMargin=MARGIN,
        rightMargin=MARGIN,
        topMargin=MARGIN + page.top,
        bottomMargin=MARGIN + SIZE * 1.2 + 4,
        title=win_ansi(header.title),
        author=win_ansi(header.company_name),
        creator="decisao.net",
    )
    story: list = []
    if columns:
        story.append(table(report, data, columns, widths))
    count = next((v for k, v in totals if k == "count"), 0)
    parts = [f"<b>Total ({count})</b>"]
    for column in columns:
        if column.sum:
            value = next((v for k, v in totals if k == column.key), None)
            parts.append(escape(win_ansi(f"   ·   {column.label}: {format_cell(value, column.kind)}")))
    story += [Spacer(0, 6), Paragraph("".join(parts), PARAGRAPH)]
    if not data.rows:
        story += [Spacer(0, 6), para("Nenhum registro encontrado para os filtros informados.", ITALIC)]
    for note in data.notes:
        story += [Spacer(0, 2), para(note, PARAGRAPH)]
    document.build(story, onFirstPage=page.draw, onLaterPages=page.draw, canvasmaker=numbered(page))
    return out.getvalue()


def table(report: Report, data: Data, columns, widths) -> Table:
    """The table header (repeated on every page), the rows, and with groups their headers and
    subtotals"""

    def cells(values: list[str], bold: bool = False) -> list:
        out = []
        for column, text in zip(columns, values, strict=True):
            right = column.kind != TEXT
            s = (BOLD_RIGHT if right else BOLD) if bold else (CELL_RIGHT if right else CELL)
            out.append(para(text, s))
        return out

    rows = [cells([c.label for c in columns], bold=True)]
    commands = [
        ("BACKGROUND", (0, 0), (-1, 0), LIGHTEN3),
        ("VALIGN", (0, 0), (-1, -1), "TOP"),
        ("LEFTPADDING", (0, 0), (-1, -1), PADDING),
        ("RIGHTPADDING", (0, 0), (-1, -1), PADDING),
        ("TOPPADDING", (0, 0), (-1, -1), PADDING),
        ("BOTTOMPADDING", (0, 0), (-1, -1), PADDING),
    ]
    summed = any(c.sum for c in columns)
    group = None
    sums: list[Decimal | None] = [None] * len(columns)

    def subtotal() -> None:
        values = []
        for i, column in enumerate(columns):
            if sums[i] is not None and column.sum:
                values.append(format_cell(sums[i], column.kind))
            else:
                values.append("Subtotal" if i == 0 else "")
        commands.append(("LINEABOVE", (0, len(rows)), (-1, len(rows)), 0.5, colors.black))
        rows.append(cells(values, bold=True))

    for row in data.rows:
        current = row.get("group")
        if report.group and isinstance(current, str) and current != group:
            if group is not None and summed:
                subtotal()
            group = current
            sums = [None] * len(columns)
            n = len(rows)
            commands += [("SPAN", (0, n), (-1, n)), ("TOPPADDING", (0, n), (-1, n), 6 + PADDING)]
            rows.append([para(current, GROUP)] + [""] * (len(columns) - 1))
        values = []
        for i, column in enumerate(columns):
            value = row.get(column.key)
            n = number_of(value)
            if column.sum and n is not None:
                sums[i] = n if sums[i] is None else sums[i] + n
            values.append(format_cell(value, column.kind))
        commands.append(("LINEBELOW", (0, len(rows)), (-1, len(rows)), 0.25, LIGHTEN2))
        rows.append(cells(values))
    if group is not None and summed:
        subtotal()
    result = Table(rows, colWidths=widths, repeatRows=1, hAlign="LEFT")
    result.setStyle(TableStyle(commands))
    return result
