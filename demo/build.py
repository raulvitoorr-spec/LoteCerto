"""Prepare the standalone browser demo from the application's shared UI."""
from pathlib import Path
from shutil import copyfile
from sys import argv

root = Path(__file__).resolve().parents[1]
source = root / "src/LoteCerto.Api/wwwroot"
target = Path(argv[1]) if len(argv) > 1 else root / "dist-demo"
target.mkdir(parents=True, exist_ok=True)

for asset in ("dashboard.js", "styles.css"):
    copyfile(source / asset, target / asset)
copyfile(root / "demo/browser-db.js", target / "browser-db.js")
copyfile(root / "docs/painel.png", target / "painel.png")

html = (source / "index.html").read_text(encoding="utf-8")
entry = '<script src="./dashboard.js" defer></script>'
assert html.count(entry) == 1
html = html.replace(entry, '<script src="./browser-db.js" defer></script>\n  ' + entry)
social = """<meta name="description" content="Experimente cadastro, estoque e expedição de revestimentos cerâmicos no navegador.">
  <meta property="og:type" content="website">
  <meta property="og:title" content="LoteCerto · Estoque e expedição de revestimentos">
  <meta property="og:description" content="Cadastre um lote, reserve caixas e acompanhe a expedição. Demonstração interativa sem instalação.">
  <meta property="og:url" content="https://raulvitoorr-spec.github.io/LoteCerto/">
  <meta property="og:image" content="https://raulvitoorr-spec.github.io/LoteCerto/painel.png">"""
html = html.replace("</head>", "  " + social + "\n</head>")
(target / "index.html").write_text(html, encoding="utf-8")
(target / ".nojekyll").touch()
print(f"Demonstração gerada em {target.resolve()}")

