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
ROLE = re.compile(r"\*\*\[.+ · .+\]\*\*")
BANNER = re.compile(r"> (\S+) \*\*.+ · .+ · .+\*\*")
LOGIN = re.compile(r"su - [a-z_][a-z0-9_.-]{0,63}")
EDIT_HEADING = "**✏️ 이 장비에 맞게 바꿀 값**"
COPY_LABEL = "**그대로 실행**"
EDIT_END = "# 여기부터는 그대로"
DEVICE_INPUTS = {
    "r": ("런처 폴더", "기본 런처 UeDtLauncher가 들어 있는 폴더의 전체 경로",
          "`uedt-linux status`의 기본 런처 경로에서 마지막 파일 이름 제외"),
    "c": ("설정 파일", "이 장비의 기존 설정 JSON 전체 경로", "`uedt-linux status`에서 설정 경로 확인"),
    "app_dir": ("앱 설치 폴더", "등록 계정의 앱 전용 로컬 경로", "사용할 설치 경로의 상위 폴더 권한 확인"),
    "track": ("앱 트랙", "`프로젝트:환경:채널`", "`uedt-server app status`에서 게시한 트랙 확인"),
}
INPUT_LINE = re.compile(r"^\(?(r|c|app_dir|track)='[^'\n]+'(?:; u=\./UeDtLauncher)?$")
POWERSHELL_INPUTS = {
    "active": ("활성 EXE", "점검할 승인 실행 파일의 전체 경로", "업데이트 확인의 활성 위치를 지원 담당자와 대조"),
    "config": ("설정 파일", "같은 런처의 설정 JSON 전체 경로", "지원 담당자가 확인한 등록 설정 사용"),
    "version": ("승인 버전", "점검할 릴리스 버전", "지원 담당자가 준 승인 버전과 대조"),
    "commit": ("승인 커밋", "승인 커밋 전체 40자리", "지원 담당자가 준 전체 커밋과 대조"),
    "package": ("UE 패키지", "실제 UE ZIP 또는 폴더의 전체 경로", "탐색기에서 원본 ZIP 또는 폴더 확인"),
}
POWERSHELL_INPUT_LINE = re.compile(r"^\$(active|config|version|commit|package) = '(?:[^']|'')+'$", re.I)
POWERSHELL_VARIABLE = r"\$(?:\{(?P<braced>[\w:]+)\}|(?P<plain>[\w:]+)|(?P<status>\?))"
POWERSHELL_TOKEN = re.compile(
    r"(?P<comment>\#[^\n]*)|(?P<literal>'(?:''|[^'])*')|(?P<string>\"(?:\x60.|[^\"\x60])*\")|"
    r"(?P<escaped>\x60[^\n])|(?P<assignment>\$[A-Za-z_]\w*[ \t]*=(?!=))|"
    + POWERSHELL_VARIABLE + r"|(?P<end>[;\n{}])"
)
WINDOWS_DEVICE_PATH = re.compile(
    r"\b[A-Za-z]:[\\/]|(?<!\\)\\\\[^\\\s]+\\|\.[\\/](?:[^\s'\"]*[\\/])?(?:demo|sample|example)[ ._\\/-]"
    r"|['\"](?:demo|sample|example)(?:[ ._-][^'\n\"\\/]+)?\.(?:zip|exe|json|ps1)['\"]",
    re.I,
)


def check_powershell_variables(source):
    # Guide blocks use simple local assignments. Do not assume an interactive session's variables.
    defined = {"true", "false", "null", "pwd", "lastexitcode", "?"}
    pending = set()

    def check(name):
        name = name.lower()
        if name not in defined and not name.startswith("env:"):
            raise ValueError("PowerShell 블록 안에서 값을 먼저 지정하세요 · $" + name)

    for token in POWERSHELL_TOKEN.finditer(source):
        if token["assignment"]:
            pending.add(token["assignment"].split("=", 1)[0].strip()[1:].lower())
        elif token["end"]:
            defined.update(pending)
            pending.clear()
        elif token["string"]:
            value = re.sub(r"\x60.", "", token["string"])
            for variable in re.finditer(POWERSHELL_VARIABLE, value):
                check(variable["braced"] or variable["plain"] or variable["status"])
        elif token["braced"] or token["plain"] or token["status"]:
            check(token["braced"] or token["plain"] or token["status"])


def copy_instructions(source, language):
    lines = source.splitlines()
    powershell = language == "powershell"
    matcher = POWERSHELL_INPUT_LINE if powershell else INPUT_LINE
    fields = POWERSHELL_INPUTS if powershell else DEVICE_INPUTS
    edits = [(index, match[1].lower()) for index, line in enumerate(lines) if (match := matcher.fullmatch(line))]
    if powershell:
        check_powershell_variables(source)
        edit_indexes = {index for index, _ in edits}
        if any(WINDOWS_DEVICE_PATH.search(line) for index, line in enumerate(lines) if index not in edit_indexes):
            raise ValueError("PowerShell의 장비별 절대 경로를 블록 맨 위 수정 줄에 넣으세요.")
        if re.search(r"\bGet-FileHash\s+-LiteralPath\b", source, re.I) and not re.search(
                r"\bGet-FileHash\s+-LiteralPath\s+\.\\launcher-win-x64\.zip(?=\s)", source, re.I):
            raise ValueError("승인 ZIP 확인 대상은 launcher-win-x64.zip이어야 합니다.")
        if re.search(r"\[IO\.File\]::ReadAllBytes\(", source, re.I) and not re.search(
                r"\[IO\.File\]::ReadAllBytes\(\(Join-Path \$PWD 'prepare-launcher-folder\.ps1'\)\)", source, re.I):
            raise ValueError("승인 준비 스크립트 확인 대상은 prepare-launcher-folder.ps1이어야 합니다.")
    if not edits and EDIT_END not in lines:
        if powershell and "Get-Variable -Name uedtPrep" in source:
            return COPY_LABEL + " · 앞 단계와 같은 창에서 실행"
        return COPY_LABEL
    count = len(edits)
    if (not count or [index for index, _ in edits] != list(range(count)) or
            len(lines) <= count + 1 or lines[count] != EDIT_END or lines.count(EDIT_END) != 1):
        raise ValueError("바꿀 줄을 블록 맨 위에 모으고 '여기부터는 그대로'를 표시하세요.")
    if any(not re.search(r'\$(?:\{' + name + r'\}|' + name + r'\b)', "\n".join(lines[count + 1:]),
                         re.I if powershell else 0)
           for _, name in edits):
        raise ValueError("바꿀 값을 아래 명령에서 사용하세요.")
    return "\n".join((EDIT_HEADING, "", "| 항목 | 넣을 값 | 확인 방법 |", "|---|---|---|",
                      *("| " + " | ".join(fields[name]) + " |" for _, name in edits)))


def format_guide(guide):
    lines = guide.splitlines()
    chapter = step = fence = None
    headings = []
    icons = set()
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
            banner = BANNER.fullmatch(lines[index + 2]) if len(lines) > index + 2 else None
            if not banner or banner[1] in icons:
                raise ValueError("Guide chapters need a distinct icon and device, account and task banner: " + line)
            icons.add(banner[1])
        elif match := STEP.fullmatch(line):
            step = match[1]
            if len(lines) <= index + 2 or not ROLE.fullmatch(lines[index + 2]):
                raise ValueError("Guide step is missing its device and account: " + line)
        elif marker:
            fence = marker[1]
            if marker[2] in COPY:
                if chapter is None or step is None:
                    raise ValueError("Copy block without a numbered chapter and step at line {}".format(index + 1))
                blocks[index] = (chapter, step)
            elif marker[2] == "text":
                blocks[index] = None
            elif marker[2] == "sh":
                if chapter in {None, "5", "6"} or len(lines) <= index + 2 or not (
                        LOGIN.fullmatch(lines[index + 1]) and lines[index + 2] == fence
                        and index >= 2 and "`id -un`" in lines[index - 2]):
                    raise ValueError("Login must be a standalone command with a same-account check")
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
