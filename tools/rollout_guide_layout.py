"""Lay out the final guide after all site-specific command blocks are expanded."""

from collections import Counter
import re

from markdown_anchors import heading_slug


CHAPTER = re.compile(r"## (\d+)\. (.+)")
STEP = re.compile(r"### (\d+)단계 · .+")
FENCE = re.compile(r"(`{3,}|~{3,})([a-z0-9-]*)")
COPY = {"bash", "powershell"}
CONTENTS = "<!-- contents:begin -->\n<!-- contents:end -->"
CONTENTS_SECTION = re.compile(r"<!-- contents:begin -->\n.*?<!-- contents:end -->", re.S)
LABEL = re.compile(r"\*\*(?:\d+장 \d+단계 · 블록 \d+/\d+|출력 예시)\*\*")


def format_guide(guide):
    lines = guide.splitlines()
    chapter = step = fence = None
    headings = []
    blocks = {}
    for index, line in enumerate(lines):
        marker = FENCE.fullmatch(line)
        if fence is not None:
            if marker and not marker[2] and marker[1].startswith(fence):
                fence = None
            continue
        if match := CHAPTER.fullmatch(line):
            chapter, step = match[1], None
            headings.append(line[3:])
        elif match := STEP.fullmatch(line):
            step = match[1]
        elif marker:
            fence = marker[1]
            if marker[2] in COPY:
                if chapter is None or step is None:
                    raise ValueError("Copy block without a numbered chapter and step at line {}".format(index + 1))
                blocks[index] = (chapter, step)
            elif marker[2] == "text":
                blocks[index] = None
            else:
                raise ValueError("Unknown guide fence at line {}".format(index + 1))
        elif LABEL.fullmatch(line):
            raise ValueError("Guide block labels must be generated")
    if fence is not None or lines.count("<!-- contents:begin -->") != 1 or CONTENTS not in guide:
        raise ValueError("Invalid guide fences or contents marker")
    total = Counter(key for key in blocks.values() if key is not None)
    seen = Counter()
    output = []
    for index, line in enumerate(lines):
        if index in blocks:
            key = blocks[index]
            if key is None:
                label = "출력 예시"
            else:
                seen[key] += 1
                label = "{}장 {}단계 · 블록 {}/{}".format(*key, seen[key], total[key])
            output.extend(["**" + label + "**", ""])
        output.append(line)
    contents = "\n".join("- [{}](#{})".format(title, heading_slug(title)) for title in headings)
    return ("\n".join(output) + "\n").replace(
        CONTENTS, "<!-- contents:begin -->\n## 목차\n\n" + contents + "\n<!-- contents:end -->", 1)


def check_layout(guide):
    bare = re.sub(r"(?m)^" + LABEL.pattern + r"\n\n", "", guide)
    bare, count = CONTENTS_SECTION.subn(CONTENTS, bare)
    if count != 1 or format_guide(bare) != guide:
        raise ValueError("Guide contents or copy block labels differ from the rendered headings and fences")
