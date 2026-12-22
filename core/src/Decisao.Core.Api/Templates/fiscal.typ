#let d = json("report.json")
#set document(title: d.title)
#set page(paper: "a4", margin: 18mm, numbering: "1 / 1")
#set text(font: ("DejaVu Sans", "Libertinus Serif"), lang: "pt", size: 10pt, ligatures: false)
#text(size: 15pt, weight: "bold", fill: rgb("#183447"), d.title)
#line(length: 100%, stroke: 1pt + rgb("#116c69"))
#if d.warning != "" { block(text(weight: "bold", fill: rgb("#942f19"), d.warning)) }
#for item in d.lines { par(item) }
#v(6pt)
#block(width: 100%, fill: rgb("#e6f3f2"), inset: 9pt, strong(d.total))
