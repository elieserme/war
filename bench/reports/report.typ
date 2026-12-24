#let r = json("report.json")
#let ink = rgb("#183447")
#let accent = rgb("#116c69")
#set document(title: r.title, author: r.company)
#set text(font: ("DejaVu Sans", "Libertinus Serif"), size: 8pt, lang: "pt", fill: ink, ligatures: false)
#set page(
  paper: "a4", flipped: r.landscape, margin: (x: 13mm, top: 14mm, bottom: 18mm),
  footer: context [
    #line(length: 100%, stroke: 0.5pt + rgb("#c5d6dc"))
    #text(size: 7pt, r.footer) #h(1fr) Página #counter(page).get().first() de #counter(page).final().first()
  ],
)
#grid(columns: (auto, 1fr), gutter: 9pt, align: horizon,
  if r.logo { image(bytes(read("logo.bin", encoding: none)), width: 32pt, height: 32pt, fit: "contain") },
  [#text(size: 9pt, fill: accent, r.company)\ #text(size: 15pt, weight: "bold", r.title)]
)
#v(5pt)
#r.filters.join("  ·  ")
#v(4pt)
#set text(size: if r.labels.len() > 9 { 6.6pt } else { 7.5pt })
#if r.rows.len() == 0 {
  [Nenhum registro encontrado para os filtros informados.]
} else {
  let totals = if r.totals.any(t => t != "") {
    r.totals.map(t => table.cell(fill: rgb("#d7edea"), strong(t)))
  } else { () }
  table(
    columns: r.labels.len(),
    align: (x, y) => if r.numeric.at(x) { right } else { left },
    inset: (x: 3pt, y: 4pt),
    stroke: none,
    fill: (x, y) => if y == 0 { ink } else if calc.even(y) { rgb("#f0f5f7") },
    table.header(..r.labels.map(label => text(fill: white, weight: "bold", label))),
    ..r.rows.flatten(),
    ..totals,
  )
}
#for note in r.notes { par(note) }
