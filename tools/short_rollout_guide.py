"""Render and validate the short rollout guide and its company value table."""

import ast
import hashlib
from importlib import import_module
import json
from pathlib import Path
import re

from markdown_anchors import heading_slug
from markdown_shell_blocks import BASH_LIST_OPERATOR, bash_command_lines, bash_first_command, bash_tokens, shell_block_errors
from rollout_guide_layout import EDIT_END, copy_instructions


TABLE_START = "<!-- company-values:begin -->\n"
TABLE_END = "\n<!-- company-values:end -->"
CONTENTS_START = "<!-- contents:begin -->\n"
CONTENTS_END = "\n<!-- contents:end -->"
BLOCK_DEVICE = re.compile(r" *# \[([^\]\n]+)\] ([^\n]+)\n")
SERVER_DEVICE = "Linux 패키징 배포 서버"
LINUX_DEVICE = "Linux 런처 클라이언트"
WINDOWS_DEVICE = "Windows 런처 클라이언트"
DEVICE_ICONS = {SERVER_DEVICE: "🟦", LINUX_DEVICE: "🟧", WINDOWS_DEVICE: "⬜", "개발 PC": "⬛"}
TOC_LINK = "[⬆ 목차로](#toc)"
TABLE_HEADER = "| 이름 | 설명 | 기본값 또는 예시 | 회사 값 |\n|---|---|---|---|"
PRIVATE_NOTICE = "> **회사 내부용, 외부에 올리지 마세요**"
LEGACY_VALUES = {
    "서버 계정": ("패키징 서버의 일반 운영 계정", "demo-server-user", "account"),
    "Linux 계정": ("런처를 쓰는 Linux 사용자", "demo-linux-user", "account"),
    "Linux 런처 폴더": ("Linux 런처가 있는 전체 경로", "/home/demo-linux-user/uedt-launcher", "linuxPath"),
    "Linux 설정 파일": ("등록 설정의 전체 경로", "/home/demo-linux-user/config/pc.json", "linuxConfig"),
    "Linux 새 PC 이름": ("처음 등록할 Linux PC 이름", "sample-client-01", "pcName"),
    "서버 주소": ("서버의 호스트 이름 또는 IPv4", "updates.example.test", "host"),
    "서버 포트": ("새 서버의 공개 HTTP 포트", "80", "port"),
    "서명 키 이름": ("승인된 공개 키 식별자", "demo-signing-id", "label"),
    "공용 PC 계정": ("공용 PC에서 런처를 쓸 컴퓨터 또는 도메인과 계정", r"DEMO\DemoUser", "windowsAccount"),
    "공용 PC 폴더": ("공용 PC 배치 폴더의 전체 경로", r"D:\Demo Launcher", "windowsPath"),
}
LEGACY_NEW_LINUX_VALUES = {
    "Linux 새 PC 계정": ("신규 설치에 쓸 Linux 계정 (비우면 Linux 계정)", "demo-new-linux-user", "account"),
    "Linux 새 설치 상위 폴더": ("새 PC 이름 폴더를 만들 절대 경로 (비우면 기존 런처의 상위)", "/home/demo-new-linux-user/uedt-launchers", "linuxPath"),
}
VALUES = {name: LEGACY_VALUES[name] for name in ("서버 계정", "서버 주소", "서버 포트", "서명 키 이름")}
VALUES["서버 계정"] = (f"{SERVER_DEVICE}의 일반 운영 계정", "demo-server-user", "account")
ALL_VALUES = {**LEGACY_VALUES, **LEGACY_NEW_LINUX_VALUES}
# Use the same character classes in Windows PowerShell and Python. Quotes, escapes,
# whitespace other than an interior space, and shell/Markdown syntax are excluded.
SEGMENT = r"[A-Za-z0-9가-힣_().-]+(?: [A-Za-z0-9가-힣_().-]+)*"
HOST_LABEL = r"[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?"
RULES = {
    "account": r"[a-z_][a-z0-9_.-]{0,63}",
    "label": r"[A-Za-z0-9][A-Za-z0-9_.-]{0,63}",
    "pcName": r"[A-Za-z0-9][A-Za-z0-9_.-]{0,59}",
    "host": rf"{HOST_LABEL}(?:\.{HOST_LABEL})*",
    "port": r"[1-9][0-9]{0,4}",
    "linuxPath": rf"(?:/{SEGMENT})+",
    "linuxConfig": rf"(?:/{SEGMENT})+\.json",
    "windowsAccount": rf"{SEGMENT}\\{SEGMENT}",
    "windowsPath": rf"[A-Za-z]:\\{SEGMENT}(?:\\{SEGMENT})*",
}
CHAPTER = re.compile(r"^## (\d+)\. (.+)$", re.M)
STEP = re.compile(r"^### (?:▸ )?(.+)$", re.M)
FENCE = re.compile(r"^ *(\x60{3,}|~{3,})(\w*) *\n(.*?)^ *\1 *$", re.M | re.S)
ROLE = re.compile(r"^\[장비 · 계정\] \S.*$", re.M)
RESULT = re.compile(r"^ {0,3}정상 화면 · \S.*$", re.M)
END = "여기까지 하면 이 장은 끝입니다."
LEGACY_CHAPTER_TITLES = (
    "패키징 서버 업데이트", "패키징 서버 처음 설치", "Linux 런처 업데이트", "Linux 런처 처음 설치",
    "Windows 런처 업데이트", "Windows 런처 처음 설치", "주의사항", "3D 앱 패키지 올리기와 등록",
    "짧은 명령 모음", "제거와 복구",
)
CHAPTER_TITLES = (
    f"{SERVER_DEVICE} 업데이트", f"{SERVER_DEVICE} 처음 설치", f"{LINUX_DEVICE} 업데이트", f"{LINUX_DEVICE} 처음 설치",
    f"{WINDOWS_DEVICE} 업데이트", f"{WINDOWS_DEVICE} 처음 설치", *LEGACY_CHAPTER_TITLES[6:],
)
COMMAND_CHAPTERS = {1, 2, 3, 4, 5, 6, 8}
REQUIRED_BLOCK_COUNTS = {1: (0, 1), 2: (1, 1, 0, 1), 3: (1,), 4: (1, 1, 1, 2),
                         5: (0,), 6: (1, 0, 1, 0), 8: (1, 1, 1, 1, 1)}
NEW_LINUX_BLOCK_COUNTS = (1, 1, 0, 1, 0, 1, 1, 2)
LINUX_INSTALL_STEP = "4/8 런처 설치와 공개 요청 만들기"
MODERN_BLOCK_COUNTS = {**REQUIRED_BLOCK_COUNTS, 2: (1, 1, 0, 1, 0), 8: (0, 0, 0, 1, 0, 1, 1)}
GENERAL_EXE_TOKEN = "@GENERAL_EXE_SHA256@"
FIRST_START_STEP = "[선택] 1.2.3에서 1.2.4 첫 시작에 실패한 경우"
GUIDE_VERSION = re.compile(r"# DT 런처 (\d+\.\d+\.\d+) 반영 가이드\n")
HELP_SECTIONS = {"[선택] 패키징 서버 명령": "uedt-server", "[선택] Linux 런처 명령": "uedt-linux"}
SHARED_HELP_SECTIONS = {
    f"[선택] {SERVER_DEVICE} 명령": "uedt-server",
    "[선택] Linux 런처 명령": "uedt-linux",
}
LINUX_REPAIR_STEP = "[선택] 권한 오류가 나왔을 때만"
LINUX_REPAIR_MAX_LINES = 15
MAX_BLOCK_LINES = 10
PC_PLACEHOLDERS = {"demo-linux-pc", "example-linux-pc", "your-linux-pc", "your-pc-name", "pc-name"}
RISK_WARNINGS = {
    "[제거] Linux": "에서 런처를 계속 쓸 때",
    "[제거] Windows": "에서 런처를 계속 쓸 때",
    "[복구] 서버와 런처 권장판": "서버 복구를 승인하지 않았으면",
    "[복구] 3D 앱 권장판": "앱 복구를 승인하지 않았으면",
}
RISK_WARNING = re.compile(r"^> \*\*하면 안 되는 때\*\* · (.+)$", re.M)
HELP_COMMANDS = {
    "uedt-server": {"update", "check", "verify", "status", "rollback", "init", "enroll", "app", "log clean", "help"},
    "uedt-linux": {"update", "status", "disk status", "location", "uninstall", "setup", "log clean",
                   "enroll-finish", "enroll-retry", "run", "adopt", "help"},
}
HELP_OPTIONS = {
    "uedt-server": {"--code", "--version", "--keep"},
    "uedt-linux": {"--launcher", "--config"},
}
DANGEROUS = re.compile(
    r"\b(?:uedt-(?:server|linux)|UeDtLauncher(?:\.exe)?)['\x22]?\s+(?:app\s+)?(?:uninstall|rollback)\b"
    r"|\buninstall-launcher\.cmd\b", re.I)
FORBIDDEN = re.compile(
    r"(?<![\w/\\'.-])(?:base64|ConvertFrom-Json|jq)\b(?=[ \t]+[-./'A-Za-z])"
    r"|\bprevious[_-]?(?:server[_-]?)?version[ \t]*="
    r"|--(?:expect|version)(?:[= \t]+)[\x60'\x22]?1\.2\.[012]\b"
    r"|(?:^|[\s'\x22])[A-Za-z0-9+/]{120,}={0,2}(?=$|[\s'\x22])",
    re.I | re.M,
)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def marked(text, start, end):
    before, separator, rest = text.partition(start)
    body, closing, after = rest.partition(end)
    require(separator and closing and start not in rest and end not in after, "가이드 표식 · " + start.strip())
    return before, body, after


def value_table(values=None, *, fields=VALUES):
    values = values or {}
    rows = [TABLE_HEADER]
    rows.extend(f"| {name} | {description} | {example} | {values.get(name) or ''} |"
                for name, (description, example, _) in fields.items())
    return TABLE_START + "\n".join(rows) + TABLE_END


def company_value_fields(version):
    return LEGACY_VALUES if version in {"1.2.3", "1.2.4"} else VALUES


def validate_values(values, *, fields=VALUES):
    require(isinstance(values, dict) and values.keys() <= ALL_VALUES.keys(), "회사 값 · 알 수 없는 칸")
    values = {name: values[name] for name in fields if name in values}
    for name, (_, _, rule) in fields.items():
        value = values.get(name)
        if name in LEGACY_NEW_LINUX_VALUES and value in (None, ""):
            continue
        valid = isinstance(value, str) and len(value) <= 253 and re.fullmatch(RULES[rule], value)
        if valid and rule == "port":
            valid = int(value) == 80
        if valid and rule == "pcName":
            valid = not value.endswith(".") and value.lower() not in PC_PLACEHOLDERS
        if valid and rule == "host" and re.fullmatch(r"[0-9.]+", value):
            octets = value.split(".")
            valid = len(octets) == 4 and all(
                len(part) <= 3 and str(int(part)) == part and int(part) <= 255 for part in octets)
        if valid and rule in {"linuxPath", "linuxConfig", "windowsPath", "windowsAccount"}:
            parts = re.split(r"[/\\]", value)
            valid = all(part not in {".", ".."} for part in parts)
            if valid and rule == "windowsPath":
                valid = all(not part.endswith(".") and not re.fullmatch(
                    r"(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?", part, re.I)
                            for part in parts[1:])
        require(valid, "회사 값 · " + name)
    return values


def read_saved_values(path, unique_object, *, fields=VALUES):
    with path.open("rb") as stream:
        data = stream.read(65537)
    require(len(data) <= 65536, "회사 값 파일 크기를 확인하세요.")
    return validate_values(json.loads(data.decode("utf-8-sig"), object_pairs_hook=unique_object), fields=fields)


def render_company(public, values):
    version = GUIDE_VERSION.match(public)
    require(version, "가이드 버전")
    fields = company_value_fields(version[1])
    values = validate_values(values, fields=fields)
    before, _, after = marked(public, TABLE_START, TABLE_END)
    replacements = {example: values[name] for name, (_, example, kind) in fields.items()
                    if kind not in {"host", "port"}}
    replacements["http://updates.example.test:80"] = f"http://{values['서버 주소']}:{values['서버 포트']}"
    pattern = re.compile("|".join(re.escape(value) for value in sorted(replacements, key=len, reverse=True)))
    company = pattern.sub(lambda match: replacements[match[0]], before + value_table(values, fields=fields) + after)
    # Keep the example column identical so the generated document is self-explanatory.
    before, _, after = marked(company, TABLE_START, TABLE_END)
    first, rest = before.split("\n", 1)
    return first + "\n\n" + PRIVATE_NOTICE + "\n" + rest.lstrip("\n") + value_table(values, fields=fields) + after


linux_new_install_step = import_module("rollout-guide-blocks").linux_new_install_step


def uses_device_labels(document):
    return tuple(map(int, GUIDE_VERSION.match(document)[1].split("."))) >= (1, 2, 5)


def device_banner(block):
    role = BLOCK_DEVICE.match(block[3])
    require(role and role[1] in DEVICE_ICONS, "명령 첫 줄에 장비와 계정을 표시하세요.")
    return f"**{DEVICE_ICONS[role[1]]} {role[1]}** · {role[2]}"


def add_device_banners(document):
    def label(block):
        indent = block[0][:len(block[0]) - len(block[0].lstrip(" "))]
        instructions = copy_instructions(BLOCK_DEVICE.sub("", block[3], count=1), block[2])
        instructions = "\n".join(indent + line if line else "" for line in instructions.splitlines())
        return f"{indent}{device_banner(block)}\n\n{instructions}\n\n{block[0]}"
    return FENCE.sub(label, document)


def contents(text):
    lines = []
    for index, chapter in enumerate(CHAPTER.finditer(text)):
        number, title = chapter.groups()
        lines.append(f"- [{number}. {title}](#chapter-{number})")
        next_chapter = CHAPTER.search(text, chapter.end())
        body = text[chapter.end():next_chapter.start() if next_chapter else len(text)]
        for i, label in enumerate(STEP.findall(body), 1):
            lines.append(f"  - [{label.replace('[', '［').replace(']', '］')}](#step-{number}-{i})")
    return "\n".join(lines)


def chapter_navigation(number):
    links = [TOC_LINK]
    if number > 1:
        links.append(f"[◀ 이전 장](#chapter-{number - 1})")
    if number < len(CHAPTER_TITLES):
        links.append(f"[다음 장 ▶](#chapter-{number + 1})")
    return " · ".join(links)


def add_navigation(text):
    intro, *chapters = re.split(r"(?=^## \d+\. )", text, flags=re.M)
    intro = intro.replace("## 목차\n", '<a id="toc"></a>\n\n## 목차\n', 1)
    chapters_and_links = []
    targets = {"#" + heading_slug(f"{i}. {title}"): f"#chapter-{i}"
               for titles in (CHAPTER_TITLES, LEGACY_CHAPTER_TITLES)
               for i, title in enumerate(titles, 1)}
    targets["#목차"] = "#toc"
    for number, chapter in enumerate(chapters, 1):
        heading, _, body = chapter.partition("\n")
        navigation = chapter_navigation(number)
        parts = re.split(r"(?=^### )", body, flags=re.M)
        sections = [parts[0]]
        for i, step in enumerate(parts[1:], 1):
            label = STEP.match(step)[1]
            anchor = f"step-{number}-{i}"
            targets["#" + heading_slug(label)] = "#" + anchor
            if number == 9 and (label == f"[선택] {SERVER_DEVICE} 명령" or HELP_SECTIONS.get(label) == "uedt-server"):
                step = step.replace("정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.",
                                    "정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.\n\n"
                                    "[1장 명령](#commands-1) · [2장 명령](#commands-2) · [8장 명령](#commands-8)")
            if number == 9 and label == "[선택] Linux 런처 명령":
                step = step.replace("정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.",
                                    "정상 화면 · 각 명령의 마지막 출력은 표에서 확인합니다.\n\n"
                                    "[3장 명령](#commands-3) · [4장 명령](#commands-4) · "
                                    "[5장 화면](#commands-5) · [6장 명령](#commands-6)")
            end, *tail = re.split(r"(?=^여기까지 하면 이 장은 끝입니다\.|^#### 이 장에서 쓰는 명령|^\[저장소 README\])",
                                  step, maxsplit=1, flags=re.M)
            end = end.replace("### ", "### ▸ ", 1).rstrip()
            sections.append(f'<a id="{anchor}"></a>\n\n{end}\n\n{TOC_LINK}\n\n' + "".join(tail))
        body = "".join(sections).rstrip()
        if number in COMMAND_CHAPTERS:
            body = body.replace("#### 이 장에서 쓰는 명령", f'<a id="commands-{number}"></a>\n\n#### 이 장에서 쓰는 명령')
        # Keep the last chapter's links before the release-wide asset table.
        body, delimiter, footer = body.partition("\n\n[저장소 README]")
        chapters_and_links.append(f'<a id="chapter-{number}"></a>\n\n{heading}\n\n{navigation}\n'
                                  + body + "\n\n" + navigation + "\n\n" + delimiter + footer)
    result = (intro + "".join(chapters_and_links)).rstrip() + "\n"
    return re.sub(r"(?<=\]\()(#[^\s)]+)(?=\))", lambda match: targets.get(match[0], match[0]), result)


def split_steps(chapter):
    headers = list(STEP.finditer(chapter))
    for index, step in enumerate(headers):
        yield step[1], chapter[step.end():headers[index + 1].start() if index + 1 < len(headers) else len(chapter)]


def check_cli_help(program, source, function_name):
    """Read the same registered commands and options used by the runtime help."""
    syntax = ast.parse(source)
    require(any(isinstance(node, ast.FunctionDef) and node.name == function_name for node in syntax.body),
            program + " · 도움말 함수 없음")
    definitions = {node.targets[0].id: node.value for node in syntax.body if isinstance(node, ast.Assign)
                   and len(node.targets) == 1 and isinstance(node.targets[0], ast.Name)}
    commands = definitions.get("COMMANDS")
    require(isinstance(commands, ast.Dict), program + " · 명령 도움말 정의 없음")

    def read_value(node):
        if isinstance(node, ast.Name):
            return read_value(definitions[node.id])
        if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Add):
            return read_value(node.left) + read_value(node.right)
        return ast.literal_eval(node)

    options = {}
    results = {}
    documented_commands = {"help"}
    for key, command in zip(commands.keys, commands.values):
        names = ast.literal_eval(key)
        name = " ".join(names)
        documented_commands.add(name if names[0] not in {"init", "app", "location"} else names[0])
        options[name] = [item.strip() for item in read_value(command.args[5])]
        results[name] = read_value(command.args[7])
    require(documented_commands == HELP_COMMANDS[program], program + " · 도움말 명령 불일치")
    flags = ast.literal_eval(definitions["HELP_FLAGS"])
    require({"help", "--help", "-help", "-h"} <= set(flags), program + " · 도움말 인수 불일치")
    if "REGISTRATION_OPTIONS" in definitions:
        options["등록 공통"] = [item.strip() for item in read_value(definitions["REGISTRATION_OPTIONS"])]
    option_sources = [item for items in options.values() for item in items]
    require(HELP_OPTIONS[program] <= set(re.findall(r"--[a-z][a-z-]*", "\n".join(option_sources))),
            program + " · 도움말 옵션 불일치")
    return flags, options, results


def help_alias_note(help_details, version):
    aliases = [flag for flag in help_details["uedt-server"][0]
               if flag != "help" and flag in help_details["uedt-linux"][0]]
    listed = ", ".join(f"`{flag}`" for flag in aliases)
    example = "app start" if version == "1.2.3" else "app add"
    return (f"{listed}로 전체 도움말을 엽니다. "
            "명령별 설명은 `uedt-server help <명령>` 또는 `uedt-linux help <명령>`으로 봅니다. "
            f"예를 들어 `uedt-server {example} -help`와 `uedt-linux location show -help`를 실행합니다.")


def detailed_help(help_details):
    lines = []
    for program, (_, commands, results) in help_details.items():
        lines.extend((f"**{program} 명령별 옵션과 정상 결과**", "",
                      "| 도움말 대상 | 옵션 | 정상 결과 |", "|---|---|---|"))
        for command, options in commands.items():
            descriptions = " · ".join("`" + item.replace("|", r"\|") + "`" for item in options)
            result = results.get(command, "각 명령에 공통 적용")
            values = (result,) if isinstance(result, str) else result
            rendered_result = " / ".join(f"`{line.strip()}`" for line in values)
            lines.append(f"| `{command}` | {descriptions or '없음'} | {rendered_result} |")
        lines.append("")
    return "\n".join(lines).rstrip()


def verify_detailed_help(document, help_details):
    _, actual, _ = marked(document, "<!-- detailed-help:begin -->\n", "\n<!-- detailed-help:end -->")
    require(actual == detailed_help(help_details), "9장 실제 도움말 명령·옵션·정상 결과 불일치")
    require(help_alias_note(help_details, GUIDE_VERSION.match(document)[1]) in document, "9장 실제 도움말 별칭 불일치")


def bash_commands(block):
    lines = block.replace("\\\n", "").splitlines()
    for _, line in bash_command_lines(enumerate(lines)):
        command = []
        for token in bash_tokens(line):
            if token.lastgroup == "operator" and token[0] in BASH_LIST_OPERATOR:
                yield bash_first_command(command)[0]
                command = []
            else:
                command.append(token)
        yield bash_first_command(command)[0]


class CompanyCommandLength(ValueError):
    def __init__(self, fields):
        self.fields = fields
        super().__init__("명령이 100자를 넘습니다. 아래 회사 값의 더 짧은 경로 또는 이름을 입력하세요 · " +
                         ", ".join(fields))


def check_short_guide(text, approved_hashes, *, local=False, company_values=None):
    """Reject unsafe sequencing, broken navigation and non-copyable commands."""
    version = GUIDE_VERSION.match(text)
    require(version, "가이드 버전")
    modern = tuple(map(int, version[1].split("."))) >= (1, 2, 4)
    require(GENERAL_EXE_TOKEN not in text, "General EXE SHA-256 자리표시가 남았습니다.")
    require(not FORBIDDEN.search(text), "금지된 묶음 또는 직전 버전 고정 값")
    _, toc, _ = marked(text, CONTENTS_START, CONTENTS_END)
    require(toc == contents(text), "목차 링크가 실제 장 제목과 다릅니다.")
    labeled = uses_device_labels(text)
    titles = CHAPTER_TITLES if labeled else LEGACY_CHAPTER_TITLES
    chapters = list(CHAPTER.finditer(text))
    require([c.groups() for c in chapters] == [(str(i), title) for i, title in enumerate(titles, 1)],
            "장 번호 또는 제목이 다릅니다.")
    if labeled:
        for block in FENCE.finditer(text):
            require(block[2] in {"bash", "powershell"}, "지원하지 않는 명령 블록")
            instructions = copy_instructions(BLOCK_DEVICE.sub("", block[3], count=1), block[2])
            expected = f"{device_banner(block)}\n\n{instructions}\n\n"
            prefix = re.sub(r"(?m)^ {1,3}(?=\S)", "", text[:block.start()])
            require(prefix.endswith(expected), "명령 바로 위에 장비, 계정과 바꿀 값 또는 그대로 실행을 표시하세요.")
    intro = text[:chapters[0].start()]
    intro_blocks = list(FENCE.finditer(intro))
    if local:
        require(not intro_blocks and "회사 로컬 빌드" in intro and PRIVATE_NOTICE in intro and
                "github.com" not in text.lower() and "Convert-CompanyRollout" not in text,
                "회사용 가이드의 로컬 빌드 표시와 링크")
    else:
        require(len(intro_blocks) == 1 and intro_blocks[0][2] == "powershell", "회사 값 변환 명령 블록")
        conversion, = intro_blocks
        conversion_pattern = (
            r"powershell -NoP -EP Bypass -File \.\\Convert-CompanyRollout\.ps1 -Guide \.\\UPDATE-GUIDE-"
            r"\d+\.\d+\.\d+\.md\n"
        ) if modern else (
            r"powershell\.exe -NoProfile -ExecutionPolicy Bypass -File \.\\Convert-CompanyRollout\.ps1 `\n"
            r"  -Guide \.\\UPDATE-GUIDE-\d+\.\d+\.\d+\.md\n"
        )
        conversion_command = BLOCK_DEVICE.sub("", conversion[3], count=1) if labeled else conversion[3]
        require(re.fullmatch(conversion_pattern, conversion_command)
            and (not modern or len(conversion_command.rstrip("\n")) <= 100)
            and RESULT.search(intro, conversion.end()), "회사 값 변환 명령과 정상 화면")
    all_blocks = len(intro_blocks)
    ids = re.findall(r'<a id="([^"]+)"></a>', FENCE.sub("", text))
    require(len(ids) == len(set(ids)), "가이드 앵커 중복")
    explicit_links = set(re.findall(r"\]\(#([a-z][a-z0-9-]*)\)", FENCE.sub("", text)))
    require(explicit_links <= set(ids), "가이드 이동 링크에 앵커 없음")
    long_fields = set()
    for index, chapter in enumerate(chapters):
        body = text[chapter.end():chapters[index + 1].start() if index + 1 < len(chapters) else len(text)]
        first_step = STEP.search(body)
        nav = chapter_navigation(index + 1)
        require(body.lstrip().startswith(nav + "\n") and body.count(nav) == 2,
                f"{chapter[1]}장 목차 이동 링크")
        require(first_step and ROLE.search(body[:first_step.start()]), f"{chapter[1]}장 장비 · 계정")
        require(re.search(r"^> \*\*\S.+\*\* · .+$", body[:first_step.start()], re.M),
                f"{chapter[1]}장 장비 배너")
        if chapter[1] in {"1", "3", "5"}:
            require(not DANGEROUS.search(body), f"{chapter[1]}장 업데이트에 제거 또는 복구 명령")
        finish = re.search(r"^" + re.escape(END) + r"(?:$|\s)", body, re.M)
        require(finish and body.count(END) == 1, f"{chapter[1]}장 끝 표시")
        required = []
        required_blocks = []
        mandatory_commands = []
        first_start_blocks = []
        risky_steps = set()
        for label, step in split_steps(body):
            require(step.splitlines().count(TOC_LINK) == 1, f"{label} · 단계 목차 이동 링크")
            warnings = RISK_WARNING.findall(step)
            if label in RISK_WARNINGS:
                risky_steps.add(label)
                require(len(warnings) == 1 and RISK_WARNING.match(step.lstrip()) and
                        RISK_WARNINGS[label] in warnings[0], f"{label} · 하면 안 되는 때 경고 위치·내용")
            else:
                require(not warnings, f"{label} · 다른 단계의 경고")
            require(ROLE.search(step), f"{label} · 장비 · 계정")
            results = RESULT.findall(step)
            require(results, f"{label} · 정상 화면")
            numbered = re.match(r"(\d+)/(\d+) (.+)", label)
            if numbered:
                require(not re.search(r"\[(?:제거|복구|선택)\]", label + step) and not DANGEROUS.search(step),
                        f"{label} · 번호에 제거·복구·선택 포함")
                required.append(tuple(map(int, numbered.groups()[:2])))
                last_required_end = body.index(results[-1])
                require(last_required_end < finish.start(), f"{chapter[1]}장 끝 표시 위치")
            else:
                require(label.startswith(("[선택]", "[제거]", "[복구]")), f"{label} · 단계 구분")
                require(chapter[1] == "10" or not label.startswith(("[제거]", "[복구]")),
                        f"{label} · 제거·복구는 10장 전용")
            blocks = list(FENCE.finditer(step))
            if numbered:
                required_blocks.append(len(blocks))
                mandatory_commands.extend((BLOCK_DEVICE.sub("", block[3], count=1) if labeled else block[3]).strip()
                                          for block in blocks)
                if labeled:
                    require(len({BLOCK_DEVICE.match(block[3])[1] for block in blocks}) <= 1,
                            f"{label} · 번호 단계에 여러 장비")
            is_first_start = chapter[1] == "7" and label == FIRST_START_STEP
            if is_first_start:
                first_start_blocks.extend(block[3] for block in blocks)
            all_blocks += len(blocks)
            require(len(blocks) <= len(results), f"{label} · 명령별 정상 화면")
            for position, block in enumerate(blocks):
                source = BLOCK_DEVICE.sub("", block[3], count=1) if labeled else block[3]
                if labeled:
                    role = BLOCK_DEVICE.match(block[3])[1]
                    require((block[2] == "bash") == (role in {SERVER_DEVICE, LINUX_DEVICE}),
                            f"{label} · 장비와 셸 불일치")
                if block[2] == "bash":
                    if labeled and chapter[1] in {"1", "2"}:
                        require(role == SERVER_DEVICE, f"{label} · {SERVER_DEVICE} 명령")
                    for command in bash_commands(source):
                        if not command:
                            continue
                        program = command[0].lstrip("(").rsplit("/", 1)[-1]
                        require(program != "base64", "금지된 묶음")
                        if labeled and program in {"uedt-server", "uedt-linux"}:
                            expected = SERVER_DEVICE if program == "uedt-server" else LINUX_DEVICE
                            require(role == expected, f"{label} · {program} 명령과 장비 불일치")
                        if labeled and program == "python3" and "rollout-linux-install.py" in command:
                            require(role == LINUX_DEVICE, f"{label} · Linux 설치 명령과 장비 불일치")
                        require(chapter[1] == "10" or not DANGEROUS.search(" ".join(command)),
                                "제거·복구는 10장 전용")
                require(chapter[1] == "10" or not DANGEROUS.search(source), "제거·복구는 10장 전용")
                next_block = blocks[position + 1].start() if position + 1 < len(blocks) else len(step)
                require(RESULT.search(step, block.end(), next_block), f"{label} · 명령 뒤 정상 화면")
                lines = [line for line in source.splitlines() if line != EDIT_END]
                is_linux_repair = chapter[1] == "3" and label == LINUX_REPAIR_STEP
                limit = LINUX_REPAIR_MAX_LINES if is_linux_repair else MAX_BLOCK_LINES
                is_linux_install = labeled and chapter[1] == "4" and label == LINUX_INSTALL_STEP
                if labeled and not is_linux_repair:
                    limit = 8
                require(0 < len(lines) <= limit, f"{label} · 블록 {limit}줄")
                for line in lines:
                    exempt = any(re.search(r"(?<![0-9a-f])" + sha + r"(?![0-9a-f])", line)
                                 for sha in approved_hashes)
                    if len(line) > 100 and not (exempt and not (is_linux_repair or is_first_start or is_linux_install)):
                        fields = {name for name, value in (company_values or {}).items() if value and value in line}
                        if company_values and line.startswith("r=") and chapter[1] == "4":
                            root_field = "Linux 새 설치 상위 폴더"
                            fields.add(root_field if company_values.get(root_field) else "Linux 런처 폴더")
                        require(local and fields, f"{label} · 한 줄 100자")
                        long_fields.update(fields)
        require(required == [(i, len(required)) for i in range(1, len(required) + 1)],
                f"{chapter[1]}장 단계 번호")
        if chapter[1] == "10":
            require(risky_steps == set(RISK_WARNINGS) and not RISK_WARNING.search(body[:first_step.start()]),
                    "10장 단계별 경고 짝")
        needs_commands = int(chapter[1]) in COMMAND_CHAPTERS
        require(bool(required) == needs_commands, f"{chapter[1]}장 필수 단계")
        block_counts = MODERN_BLOCK_COUNTS if modern else REQUIRED_BLOCK_COUNTS
        expected_counts = NEW_LINUX_BLOCK_COUNTS if labeled and chapter[1] == "4" else block_counts.get(int(chapter[1]), ())
        require(tuple(required_blocks) == expected_counts,
                f"{chapter[1]}장 필수 단계 실행 블록")
        if modern and chapter[1] == "1":
            require(re.fullmatch(r"uedt-server update --code [0-9a-f]{16}", mandatory_commands[0]),
                    "1장 기본 서버 업데이트 한 줄")
        if modern and chapter[1] == "3":
            require(mandatory_commands == ["uedt-linux update"], "3장 기본 Linux 업데이트 한 줄")
        if modern and chapter[1] == "2":
            steps = dict(split_steps(body))
            require("(#first-server-apps)" in steps.get("5/5 첫 PC용 권장판 준비", ""),
                    "2장 최초 권장판 필수 단계")
        if modern and chapter[1] == "7":
            if version[1] == "1.2.4":
                require(len(first_start_blocks) == 1 and len(first_start_blocks[0].splitlines()) == 3 and
                        re.match(r"^\$h='[0-9a-f]{64}';", first_start_blocks[0]) and
                        "--powershell $a undo" in first_start_blocks[0], "7장 General EXE SHA-256 지원 명령")
            else:
                require(not first_start_blocks, "7장 첫 시작 지원 명령은 1.2.4 전용")
        if modern and chapter[1] == "8":
            require(mandatory_commands == ["uedt-server app add", "uedt-server app promote --select",
                                           "uedt-server app status"], "8장 게시·승격·확인 명령 순서")
        if needs_commands:
            command_table = body.split("#### 이 장에서 쓰는 명령\n", 1)
            require(len(command_table) == 2 and command_table[1].count("\n| ") in range(2, 7) and
                    "(#chapter-9)" in command_table[1], f"{chapter[1]}장 명령 표")
        if chapter[1] == "9":
            sections = []
            help_sections = SHARED_HELP_SECTIONS if labeled else HELP_SECTIONS
            for label, section in split_steps(body):
                program = help_sections.get(label)
                if program:
                    sections.append(program)
                    documented = set(re.findall(r"^\| `([a-z-]+(?: [a-z-]+)?)` \|", section, re.M))
                    require(documented == HELP_COMMANDS[program], program + " · 명령 표 불일치")
                    # The adoption result can quote an option of the suggested mv command.
                    option_text = re.sub(r"`mv [^`\n]+`", "", section)
                    documented_options = set(re.findall(r"--[a-z][a-z-]*", option_text)) - {"--user"}
                    require(documented_options == HELP_OPTIONS[program], program + " · 옵션 표 불일치")
            require(sorted(sections) == sorted(HELP_COMMANDS), "9장 장비별 명령 표")
    require(all_blocks == len(list(FENCE.finditer(text))) and len(FENCE.sub("", text).split("\x60\x60\x60")) == 1,
            "단계 밖 명령 또는 닫히지 않은 블록")
    issues = list(shell_block_errors(text))
    require(not issues, "붙여넣기 점검 · " + repr(issues))
    if long_fields:
        raise CompanyCommandLength(tuple(name for name in ALL_VALUES if name in long_fields))


def local_template(template, server_sha):
    # The public template and its fingerprint are also consumed by the standalone converter.
    before, _, after = marked(template, "태그 {{TAG}}", "## 시작 버전과 바뀐 점")
    template = before + (
        "회사 로컬 빌드 · 버전 `{{VERSION}}` · 소스 커밋 `{{COMMIT}}`\n\n"
        f"서버 번들 SHA-256 `{server_sha}`\n\n"
        "같은 폴더의 [서버 업로드 파일](server-upload/) 6개와 [설치 파일](install/)을 사용합니다. "
        "같은 버전이라도 공개 Release 파일과 섞으면 서버 파일 확인이 실패합니다.\n\n"
        "## 회사 값\n\n{{VALUE_TABLE}}\n\n"
    ) + "## 시작 버전과 바뀐 점" + after
    backup = (r"\[배포 서명키 백업\]\(https://github\.com/[^\n]+\)")
    guide = (r"\[저장소 README\]\(https://github\.com/[^\n]+\)에서 운영·개발 문서로 이동합니다\.")
    for pattern, replacement in (
        (backup, "서버 운영 계정으로 검증된 번들 폴더에서 `install -d -m 0700 "
         '"$HOME/uedt-key-backups"`를 실행합니다. 이어서 `./dt-setup.sh key-backup '
         '--config ./company-dt-setup.conf --output "$HOME/uedt-key-backups/signing.pem"`을 '
         "실행하고 암호를 입력합니다. 출력된 PEM 경로를 `./dt-setup.sh key-verify "
         "--config ./company-dt-setup.conf --backup` 다음에 넣어 검증합니다."),
        (guide, "같은 빌드 폴더의 설치 파일과 `SHA256SUMS.txt`에서 승인된 파일을 확인합니다."),
    ):
        template, count = re.subn(pattern, lambda _: replacement, template)
        require(count == 1, "회사용 가이드의 링크 위치를 확인하세요.")
    return template


def render(repo, version, tag, commit, records, values=None, help_details=None, *,
           general_exe_sha256=None, local=False):
    folder = repo / "packaging"
    server = (folder / "linux/dt-setup/first-update-server.sh").read_text(encoding="utf-8").rstrip()
    require(server.count("@SERVER_BUNDLE_SHA256@") == 1, "서버 시작 블록에 확인 코드 위치가 하나 있어야 합니다.")
    server = server.replace("@SERVER_BUNDLE_SHA256@", records["ue-dt-server-rhel84.tar.gz"][1])
    linux = (folder / "company-rollout-first-linux.sh").read_text(encoding="utf-8").rstrip()
    linux = linux.replace('r=$1', "r='/home/demo-linux-user/uedt-launcher'").replace(
        'c=$2', "c='/home/demo-linux-user/config/pc.json'")
    require(help_details is not None and set(help_details) == set(HELP_COMMANDS),
            "1.2.3 가이드에는 두 도구의 실제 도움말이 필요합니다.")
    start_version = (
        f"1.2.3에서 {version} 버전으로 올립니다. 1장과 3장의 짧은 명령과 5장의 Windows 화면을 사용합니다. "
        f"이미 {version} 이상이면 업데이트 장을 건너뜁니다.\n\n"
        f"1.2.3보다 이전 버전에서 직접 올리는 경로는 {version} 최종 반영에서 확인하지 않았습니다."
        if version == "1.2.4" else
        f"승인된 릴리스의 적용 범위를 확인한 뒤 {version} 버전으로 올립니다. "
        f"이미 {version} 이상이면 업데이트 장을 건너뜁니다."
    )
    fields = {
        "VERSION": version, "TAG": tag, "COMMIT": commit, "PRIVATE_NOTICE": "",
        "START_VERSION": start_version,
        "SERVER_BOOT": server, "SERVER_INIT": server.replace(' update --code ', ' init --code '),
        "LINUX_REPAIR": linux, "CODE": records["ue-dt-server-rhel84.tar.gz"][1][:16],
        "LINUX_SHA": records["launcher-linux-x64.zip"][1], "WINDOWS_SHA": records["launcher-win-x64.zip"][1],
        "WINDOWS_PREPARE_SHA": records["prepare-launcher-folder.ps1"][1],
        "VALUE_TABLE": value_table(fields=company_value_fields(version)), "CONTENTS": "",
        "HELP_ALIASES": help_alias_note(help_details, version), "DETAILED_HELP": detailed_help(help_details),
        "ASSETS": "\n".join(f"| {name} | {size} | {sha} |" for name, (size, sha) in sorted(records.items())),
    }
    historic = version in {"1.2.3", "1.2.4"}
    template_name = f"company-rollout-{version}.md" if historic or version == "1.2.5" else "company-rollout.md"
    template = (folder / template_name).read_text(encoding="utf-8")
    if local:
        require(values is not None and version != "1.2.3", "회사 로컬 빌드 가이드의 버전과 회사 값")
        template = local_template(template, records["ue-dt-server-rhel84.tar.gz"][1])
    if version == "1.2.4":
        start = "<!-- first-start-1.2.4:begin -->\n"
        end = "<!-- first-start-1.2.4:end -->\n"
        before, recovery, after = marked(template, start, end)
        require(isinstance(general_exe_sha256, str) and re.fullmatch(r"[0-9a-f]{64}", general_exe_sha256) and
                recovery.count(GENERAL_EXE_TOKEN) == 1, "승인 General EXE SHA-256이 필요합니다.")
        template = before + recovery.replace(GENERAL_EXE_TOKEN, general_exe_sha256) + after
        before, credential_recovery, after = marked(
            template, "<!-- credential-recovery-1.2.4:begin -->\n", "<!-- credential-recovery-1.2.4:end -->\n")
        template = before + credential_recovery + after
    if not historic:
        fields["LINUX_REPAIR"] = linux.replace(
            "c='/home/demo-linux-user/config/pc.json'", "c='/home/demo-linux-user/config/pc.json'\n" + EDIT_END)
        if version == "1.2.5":
            major, minor, patch = map(int, version.split("."))
            start_version = (f"{major}.{minor}.{patch - 1}에서 {version} 버전으로 올립니다. "
                             f"이미 {version} 이상이면 업데이트 장을 건너뜁니다.")
        elif version == "1.3.0":
            start_version = (
                "1.2.3, 1.2.4, 1.2.5에서 1.3.0으로 바로 올립니다. 중간 버전을 거치지 않아도 됩니다. "
                "이미 1.3.0 이상이면 업데이트 장을 건너뜁니다.\n\n"
                "- 같은 가이드를 여러 장비에서 쓰고 각 장비의 값은 설치할 때 입력합니다.\n"
                "- Linux 런처 클라이언트에서 여러 등록 중 이번에 갱신할 대상을 고를 수 있습니다.\n"
                "- Windows 런처 클라이언트의 업데이트 실패 화면에서 전달용 지원 ID 하나를 확인할 수 있습니다."
            )
        elif version == "1.3.1":
            start_version = ("1.2.3, 1.2.4, 1.2.5, 1.3.0에서 1.3.1로 바로 올립니다. 중간 버전을 거치지 않아도 됩니다. "
                             "이미 1.3.1 이상이면 이번 업데이트 장을 건너뜁니다.")
        fields["START_VERSION"] = start_version + "\n\n" + (
            "파일과 가이드는 같은 승인 묶음에서 받습니다. 회사 로컬 빌드와 공개 Release 파일은 각자의 가이드를 사용합니다.\n\n"
            f"도구는 대화형 터미널에서 첫 줄에 [{SERVER_DEVICE}] 또는 [{LINUX_DEVICE}], 호스트 이름과 계정을 표시합니다. "
            f"{SERVER_DEVICE} 콘솔의 **8 자격 현황**, **13 등록 PC**는 폐기된 등록을 숨깁니다. "
            "숨긴 항목은 **a 모두 보기**로 열고 자격의 **사용 중 / 폐기됨 / 만료** 상태를 확인합니다."
        )
        fields["LINUX_NEW_INSTALL_COMMAND"] = linux_new_install_step(records["launcher-linux-x64.zip"][1])
        install_source = "같은 회사 빌드의 [설치 파일](install/) 폴더에 있는 " if local else "이 가이드와 함께 승인된 "
        fields["LINUX_INSTALL_ZIP_SOURCE"] = install_source + "`launcher-linux-x64.zip`"
        fields["WINDOWS_INSTALL_ZIP_SOURCE"] = install_source + "`launcher-win-x64.zip`"
    fields["CONTENTS"] = contents(template)
    public = add_navigation(re.sub(r"\{\{([A-Z_]+)\}\}", lambda match: fields[match[1]], template))
    if not historic:
        public = add_device_banners(public)
    if local:
        return render_company(public, values)
    # The Windows converter allows edits only in the company-value column.
    fingerprint = hashlib.sha256(public.encode("utf-8")).hexdigest()
    public += f"<!-- public-guide-sha256: {fingerprint} -->\n"
    return render_company(public, values) if values is not None else public
