"""Render checked-in Archify definitions using a pinned, local checkout."""
import argparse
import base64
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent
COMMIT = "9045d28304f325409b5170198633bb653fc203b9"
NAMES = ("overview", "deploy", "enrollment", "delivery-checks", "launcher-update", "server-update", "company-build")
NORMAL_FONT = '"Noto Sans KR Offline", Pretendard, "Noto Sans KR", "Malgun Gothic", sans-serif'


def checked(args, cwd, env):
    subprocess.run(args, cwd=cwd, env=env, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archify", type=Path, required=True, help="local checkout at Archify v3.3.5")
    parser.add_argument("--chrome", type=Path, required=True, help="local Chromium or Chrome executable")
    parser.add_argument("--output", type=Path, default=ROOT)
    parser.add_argument("--html-output", type=Path, help="optional separate directory for standalone HTML")
    parser.add_argument("--only", choices=NAMES, nargs="+", help="render selected figures")
    args = parser.parse_args()
    archify = args.archify.resolve()
    commit = subprocess.check_output(["git", "-C", str(archify), "rev-parse", "HEAD"], text=True).strip()
    if commit != COMMIT:
        parser.error(f"Expected Archify commit {COMMIT}, got {commit}")
    renderer = archify / "archify/bin"
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    html_output = args.html_output.resolve() if args.html_output else None
    if html_output == ROOT:
        parser.error("Choose a separate directory for standalone HTML.")
    if html_output:
        html_output.mkdir(parents=True, exist_ok=True)
    font = base64.b64encode((ROOT / "noto-sans-kr.woff2").read_bytes()).decode("ascii")
    css = ('@font-face{font-family:"Noto Sans KR Offline";font-weight:100 900;'
           'font-display:block;src:url(data:font/woff2;base64,' + font + ') format("woff2")}\n')
    theme_css = (ROOT / "theme.css").read_text(encoding="utf-8")
    env = dict(os.environ, ARCHIFY_UPDATE_CHECK_DISABLED="1", ARCHIFY_UPDATE_NOTICE_DISABLED="1",
               ARCHIFY_CHROME=str(args.chrome.resolve()))
    selected = args.only or NAMES
    with tempfile.TemporaryDirectory(prefix="uedt-archify-render-") as temporary:
        work = Path(temporary)
        for name in selected:
            for phone in (False, True):
                source_name = name + ("-phone" if phone else "")
                specification = ROOT / f"{source_name}.json"
                data = json.loads(specification.read_text(encoding="utf-8"))
                shutil.copyfile(specification, work / specification.name)
                html_file = work / f"{source_name}.html"
                checked(["node", str(renderer / "archify.mjs"), "finalize", data["diagram_type"],
                         specification.name, html_file.name, "--quality", "showcase", "--json"], work, env)
                if html_output and not phone:
                    html = html_file.read_text(encoding="utf-8")
                    style = css + theme_css + f'html,body,button,select,input,svg text{{font-family:{NORMAL_FONT}!important}}\n'
                    html = html.replace("</head>", f"<style>{style}</style></head>", 1)
                    if name in ("deploy", "company-build"):
                        html = html.replace("<svg viewBox=", '<svg data-doc-flow="" viewBox=', 1)
                    if name in ("delivery-checks", "server-update"):
                        html = html.replace("<svg viewBox=", '<svg data-doc-centered="" viewBox=', 1)
                    if name == "overview":
                        html = html.replace("<svg viewBox=", '<svg data-doc-overview="" viewBox=', 1)
                        overview_css = ("svg [data-node-id] text.t-primary{transform:translateY(-2px)}"
                                        "svg [data-node-id] text.t-muted{transform:translateY(2px)}")
                        html = html.replace("</head>", f"<style>{overview_css}</style></head>", 1)
                    html = "\n".join(line.rstrip() for line in html.split("\n"))
                    (html_output / f"{name}.html").write_text(html, encoding="utf-8", newline="\n")
                for dark in (False, True):
                    theme = "dark" if dark else "light"
                    mode = "phone-dark" if phone and dark else "phone" if phone else theme
                    svg_name = f"{name}-{mode}.svg"
                    checked(["node", str(renderer / "export-svg.mjs"), html_file.name, svg_name, theme], work, env)
                    # The export carries the renderer styles. Apply the same Korean font in the offline capture.
                    (work / "font.css").write_text(css + theme_css + f"svg text{{font-family:{NORMAL_FONT}!important}}",
                                                   encoding="utf-8", newline="\n")
        checked(["node", str(ROOT / "capture.mjs"), str(args.chrome.resolve()), str(output)], work, env)
    for name in selected:
        for image in output.glob(f"{name}-*.png"):
            if image.stat().st_size > 300_000:
                from PIL import Image
                with Image.open(image) as opened:
                    indexed = opened.convert("RGB").quantize(colors=256)
                indexed.save(image, optimize=True)
                if image.stat().st_size > 300_000:
                    raise ValueError(f"PNG exceeds 300 KB: {image}")


if __name__ == "__main__":
    main()
