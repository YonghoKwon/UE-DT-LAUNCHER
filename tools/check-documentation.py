"""Check the maintained documentation boundary and local Markdown links (no app execution)."""
from ci_text import configure_console
configure_console()
from functools import lru_cache
from pathlib import Path
from urllib.parse import unquote
import re
import subprocess
from markdown_anchors import anchors

root = Path(__file__).resolve().parents[1]
docs = root / "docs"
managed = {"README.md", "AGENTS.md", "IMPROVEMENTS.md", "PROJECT_GOALS.md"}
root_documents = {p.name for p in root.glob("*.md")}
if "CLAUDE.local.md" in root_documents:
    tracked_local = subprocess.check_output(
        ["git", "ls-files", "--cached", "--", "CLAUDE.local.md"], cwd=root
    )
    if not tracked_local:
        root_documents.remove("CLAUDE.local.md")
assert root_documents == managed, f"Unexpected root Markdown layout: {sorted(root_documents)}"
reference = docs / "reference"
expected = {"README.md", "feature-workflow.md", "distribution-workflow.md", "intranet-auth.md",
            "guide-03-launcher-usage.md", "launcher-user-guide.md", "launcher-ui-customization.md",
            "runtime-safety.md", "service-mode.md", "commercial-deployment.md"}
assert {p.name for p in reference.iterdir() if p.is_file()} == expected
assert {p.name for p in docs.iterdir()} == {
    "README.md", "getting-started.md", "enrollment.md", "troubleshooting.md",
    "clients", "operations", "reference", "images", "guides",
}
assert {p.name for p in (docs / "clients").iterdir() if p.is_file()} == {
    "windows.md", "linux.md", "developer.md", "managed.md",
}
assert {p.name for p in (docs / "operations").iterdir() if p.is_file()} == {
    "server.md", "release.md", "project-appearance.md", "maintenance.md", "operational-acceptance.md",
}
assert all(p.is_file() for folder in ("clients", "operations") for p in (docs / folder).iterdir())
assert all((docs / name).is_file() for name in ("README.md", "getting-started.md", "enrollment.md", "troubleshooting.md"))
assert {p.name for p in (docs / "guides").iterdir()} == {"windows-test-server.md"}
images = root / "docs/images"
lab_images = images / "windows-test-server"
screenshots = tuple(p for p in images.iterdir() if p != lab_images) + tuple(lab_images.iterdir())
assert screenshots
assert all(path.is_file() and path.suffix == ".png" for path in screenshots)
assert (reference / "archive/README.md").is_file()
required_evidence = {"deployment-safety-validation.md", "distribution-validation.md", "intranet-auth-validation.md",
                     "managed-gui-safety-validation.md", "performance-validation.md", "runtime-safety-completion-validation.md"}
assert required_evidence <= {p.name for p in (reference / "archive/validation").glob("*.md")}
assert (reference / "archive/redhat-distribution-server.md").is_file()
assert (reference / "archive/validation/intranet-auth-load-results.json").is_file()
files = sorted(root / name for name in managed)
files += sorted(docs.rglob("*.md"))
files += sorted((root / "tools").rglob("*.md"))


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


errors = []
links = 0
for path in files:
    body = path.read_text(encoding="utf-8-sig")
    for match in re.finditer(r"\]\(([^)\s]+)\)", body):
        link = match.group(1)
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
        links += 1
assert not errors, "\n".join(errors)
print(f"PASS: 4 root documents, 13 guides and index pages, legacy paths, protected evidence, "
      f"{len(files)} Markdown files, {links} local links")
