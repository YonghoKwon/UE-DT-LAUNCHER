"""Check the maintained documentation boundary and local Markdown links (no app execution)."""
from ci_text import configure_console
configure_console()
from functools import lru_cache
from pathlib import Path
from urllib.parse import unquote
import re
import subprocess
from markdown_anchors import anchors
from markdown_shell_blocks import shell_block_errors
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
reference = docs / "reference"
expected = {"README.md", "feature-workflow.md", "distribution-workflow.md", "intranet-auth.md",
            "guide-03-launcher-usage.md", "launcher-user-guide.md", "launcher-ui-customization.md",
            "runtime-safety.md", "service-mode.md", "commercial-deployment.md",
            "cli.md", "configuration.md", "security.md"}
assert {p.name for p in reference.iterdir() if p.is_file()} == expected
for legacy_directory in ("archive", "windows-lab"):
    legacy = reference / legacy_directory
    assert {p.name for p in legacy.iterdir() if p.is_file()} == {"README.md"}
    assert all(p.is_file() for p in legacy.iterdir())
assert {p.name for p in docs.iterdir()} == {
    "README.md", "getting-started.md", "enrollment.md", "troubleshooting.md",
    "clients", "operations", "reference", "images", "guides", "archive", "development",
}
assert {p.name for p in (docs / "clients").iterdir() if p.is_file()} == {
    "windows.md", "linux.md", "developer.md", "managed.md",
}
assert {p.name for p in (docs / "operations").iterdir() if p.is_file()} == {
    "server.md", "release.md", "project-appearance.md", "maintenance.md", "operational-acceptance.md",
    "company-update-guide.md", "client-registration-admin.md", "linux-commands.md",
}
assert {p.name for p in (docs / "development").iterdir() if p.is_file()} == {
    "build-test-release.md", "company-release.md", "engineering-contracts.md", "windows-lab.md",
}
assert all(p.is_file() for folder in ("clients", "operations", "development") for p in (docs / folder).iterdir())
assert all((docs / name).is_file() for name in ("README.md", "getting-started.md", "enrollment.md", "troubleshooting.md"))
assert {p.name for p in (docs / "guides").iterdir()} == {"windows-test-server.md", "UPDATE-GUIDE-1.1.7.md"}
images = root / "docs/images"
lab_images = images / "windows-test-server"
screenshots = tuple(p for p in images.iterdir() if p != lab_images) + tuple(lab_images.iterdir())
assert screenshots
assert all(path.is_file() and path.suffix == ".png" for path in screenshots)
archive = docs / "archive"
assert all((archive / name).is_file() for name in ("README.md", "IMPROVEMENTS.md", "PROJECT_GOALS.md"))
required_evidence = {"deployment-safety-validation.md", "distribution-validation.md", "intranet-auth-validation.md",
                     "managed-gui-safety-validation.md", "performance-validation.md", "runtime-safety-completion-validation.md",
                     "gui-acceptance-checklist.md"}
assert required_evidence <= {p.name for p in (archive / "validation").glob("*.md") if p.is_file()}
assert (archive / "redhat-distribution-server.md").is_file()
assert (archive / "history/agents-decisions-log.md").is_file()
assert (archive / "validation/intranet-auth-load-results.json").is_file()
files = sorted(root / name for name in managed)
files += sorted(docs.rglob("*.md"))
files += sorted((root / "tools").rglob("*.md"))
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


errors = []
links = 0
for path in files:
    body = path.read_text(encoding="utf-8-sig")
    errors.extend(f"{path.relative_to(root)}:{line}: {message}" for line, message in shell_block_errors(body))
    prose = re.sub(r"^[ \t]*(`{3,}|~{3,})[^\n]*\n.*?^[ \t]*\1[ \t]*$", "", body, flags=re.M | re.S)
    inline_links = re.findall(r"\]\(([^)\s]+)\)", prose)
    reference_links = re.findall(r"^\[[^\]\n]+\]:[ \t]+([^\s]+)", prose, re.M)
    for link in inline_links + reference_links:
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
print(f"PASS: {len(managed)} root documents, maintained guides, legacy paths, protected archive evidence, "
      f"{len(files)} Markdown files, {links} local links, interactive shell examples")
