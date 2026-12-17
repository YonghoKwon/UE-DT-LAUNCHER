"""Check the maintained documentation boundary and local Markdown links (no app execution)."""
from ci_text import configure_console
configure_console()
from collections import defaultdict
from functools import lru_cache
from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import unquote
import re
import subprocess
from markdown_anchors import anchors
from markdown_shell_blocks import shell_block_errors
from markdown_server_commands import load_server_parser, server_command_examples
from rollout_guide_layout import CONTENTS, check_layout, format_guide

root = Path(__file__).resolve().parents[1]
docs = root / "docs"
managed = {"README.md", "AGENTS.md", "CLAUDE.md"}
root_documents = {p.name for p in root.glob("*.md")}
if "CLAUDE.local.md" in root_documents:
    tracked_local = subprocess.check_output(
        ["git", "ls-files", "--cached", "--", "CLAUDE.local.md"], cwd=root
    )
    if not tracked_local:
        root_documents.remove("CLAUDE.local.md")
assert root_documents == managed, f"Unexpected root Markdown layout: {sorted(root_documents)}"
expected = {
    "": {"README.md", "changelog.md", "troubleshooting.md", "clients", "operations",
         "reference", "images", "diagrams", "development"},
    "reference": {"cli.md", "configuration.md", "security.md", "glossary.md"},
    "clients": {"windows.md", "windows-support.md", "linux.md", "managed.md"},
    "operations": {"server.md", "release.md", "operational-acceptance.md",
                   "company-build.md", "company-update-guide.md", "client-registration-admin.md", "linux-commands.md"},
    "development": {"build-test-release.md", "company-release.md", "engineering-contracts.md", "windows-lab.md"},
    "images": {"launcher-icon.png", "windows-app-removal.png", "windows-enrollment.png", "windows-launcher-removal.png", "windows-my-apps.png",
               "windows-project-storage.png", "windows-short-install.png",
               "windows-update-reapply.png", "windows-update-recovery.png"},
}
for folder, entries in expected.items():
    directory = docs / folder
    assert {entry.name for entry in directory.iterdir()} == entries, f"Unexpected layout in {directory}"
    if folder:
        assert all(entry.is_file() for entry in directory.iterdir()), f"Unexpected folder in {directory}"
    else:
        assert all((directory / name).is_file() for name in entries if name.endswith(".md"))

diagram_folder = docs / "diagrams"
diagram_names = ("overview", "deploy", "enrollment", "delivery-checks", "launcher-update", "server-update", "company-build")
diagram_modes = ("light", "dark", "phone", "phone-dark")
for name in diagram_names:
    assert (diagram_folder / f"{name}.json").is_file(), f"Missing source definition for {name}"
    assert (diagram_folder / f"{name}-phone.json").is_file(), f"Missing phone definition for {name}"
    for mode in diagram_modes:
        picture = diagram_folder / f"{name}-{mode}.png"
        assert picture.is_file() and picture.stat().st_size <= 300_000, f"Missing or oversized picture: {picture}"
assert not any(diagram_folder.glob("*.html")), "Keep generated diagram HTML outside the source directory"
for name in ("README.md", "NOTICE.md", "ARCHIFY-LICENSE.txt", "ARCHIFY-NOTICE.txt", "render.py", "capture.mjs"):
    assert (diagram_folder / name).is_file(), f"Missing diagram documentation: {name}"

files = [root / name for name in sorted(managed)]
files += sorted(docs.rglob("*.md"))
files += sorted((root / "tools").rglob("*.md"))
files += sorted((root / "artifacts/ai-progress").rglob("*.md"))
files.append(root / "packaging/company-rollout.md")
rollout_template = (root / "packaging/company-rollout-legacy.md").read_text(encoding="utf-8")
assert rollout_template.count(CONTENTS) == 1
check_layout(format_guide(rollout_template))


@lru_cache(maxsize=None)
def entry_names(directory):
    return {entry.name for entry in directory.iterdir()}


def has_exact_spelling(base, target):
    """Check spelling before resolve can normalize it on a case-insensitive host."""
    for part in Path(target).parts:
        if part == "..":
            base = base.parent
        else:
            if not base.is_dir() or part not in entry_names(base):
                return False
            base = base / part
    return True


@lru_cache(maxsize=None)
def file_anchors(path):
    return anchors(path.read_text(encoding="utf-8-sig"))


class MediaLinks(HTMLParser):
    """Collect local links from the HTML that GitHub allows inside Markdown."""

    def __init__(self, prose):
        super().__init__(convert_charrefs=True)
        self.links = []
        self.feed(prose)

    def handle_starttag(self, tag, attrs):
        attributes = dict(attrs)
        attribute = {"a": "href", "img": "src", "source": "srcset"}.get(tag)
        value = attributes.get(attribute)
        if value and tag == "source":
            self.links.extend(item.strip().split()[0] for item in value.split(",") if item.strip())
        elif value:
            self.links.append(value)


errors = []
links = 0
server_examples = 0
check_server_args = load_server_parser(root / "packaging/linux/dt-setup/tools/uedt-server")
edges = defaultdict(set)
canonical = {path.resolve() for path in files}

for path in files:
    body = path.read_text(encoding="utf-8-sig")
    errors.extend(f"{path.relative_to(root)}:{line}: {message}" for line, message in shell_block_errors(body))
    if path.is_relative_to(docs) or path == root / "README.md":
        for line, args in server_command_examples(body):
            server_examples += 1
            status, detail = check_server_args(args)
            if status:
                errors.append(f"{path.relative_to(root)}:{line}: uedt-server {' '.join(args)}\n{detail}")
    prose = re.sub(r"^[ \t]*(`{3,}|~{3,})[^\n]*\n.*?^[ \t]*\1[ \t]*$", "", body, flags=re.M | re.S)
    inline_links = re.findall(r"\]\(([^)\s]+)\)", prose)
    reference_links = re.findall(r"^\[[^\]\n]+\]:[ \t]+([^\s]+)", prose, re.M)
    for link in inline_links + reference_links + MediaLinks(prose).links:
        target, separator, fragment = link.partition("#")
        if re.match(r"^[a-zA-Z][a-zA-Z0-9+.-]*:", target):
            continue
        target = unquote(target)
        resolved = (path.parent / target).resolve() if target else path.resolve()
        if not resolved.is_relative_to(root) or not resolved.exists():
            errors.append(f"{path.relative_to(root)} -> {target}")
        elif target and not has_exact_spelling(path.parent, target):
            errors.append(f"{path.relative_to(root)} -> {target} (path spelling)")
        elif separator and fragment and resolved.suffix == ".md" and unquote(fragment) not in file_anchors(resolved):
            errors.append(f"{path.relative_to(root)} -> {link} (missing anchor)")
        if resolved in canonical:
            edges[path.resolve()].add(resolved)
        links += 1

reachable = set()
pending = [(root / "README.md").resolve()]
while pending:
    path = pending.pop()
    if path not in reachable:
        reachable.add(path)
        pending.extend(edges[path] - reachable)
for path in sorted(canonical - reachable):
    errors.append(f"{path.relative_to(root)} (unreachable from README.md)")

assert not errors, "\n".join(errors)
print(f"PASS: {len(managed)} root documents, {len(files)} reachable Markdown files, "
      f"{links} local links, {server_examples} uedt-server examples parsed without dispatch, "
      "diagram inventory, rollout template, interactive shell examples")
