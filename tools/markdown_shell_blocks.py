"""Check Markdown examples for hazards when pasted into an interactive shell."""

import re


FENCE = re.compile(r"^\s*(?P<mark>`{3,}|~{3,})\s*(?P<info>\S*)")
PS_CONTINUATION = re.compile(r"^\s*(?:catch|finally|elseif|else)\b", re.IGNORECASE)
PS_PROMPT = re.compile(r"\bRead-Host\b|^\s*(?:runas(?:\.exe)?|ssh(?:\.exe)?)\s", re.IGNORECASE)
BASH_PROMPT = re.compile(
    r"^\s*(?:ssh\s|read\s+(?:-\w+\s+)*-\w*[ps]\w*\b)"
    r"|\s(?:key-backup|key-verify|key-restore)\s+--|^\s*\S*uedt-revoke-pc\s"
    r"|\bupdate-site\.py[\"']?\s+(?:apply|rollback)\b"
    r"|^\s*(?:\w+=\S+\s+)?\S+\s+(?:run\s+--(?!help\b)|console\s+--config)"
    r"|^\s*\S+\s+client\s+revoke\b(?![^\n]*--dry-run\b)"
)


def shell_block_errors(body):
    opener = language = None
    lines = []
    for number, line in enumerate(body.splitlines(), 1):
        fence = FENCE.match(line)
        if opener is not None:
            if fence and not fence['info'] and fence['mark'].startswith(opener):
                yield from check_block(language, lines)
                opener = None
            else:
                lines.append((number, line))
        elif fence:
            opener, language = fence['mark'], fence['info'].lower()
            lines = []


def check_block(language, lines):
    if language in {'powershell', 'ps1', 'ps'}:
        prompt = PS_PROMPT
        for number, line in lines:
            if PS_CONTINUATION.match(line):
                yield number, 'put the PowerShell continuation on the same line as the preceding }'
    elif language in {'bash', 'sh', 'shell', 'zsh'}:
        prompt = BASH_PROMPT
    else:
        return

    commands = [(number, line) for number, line in lines if line.strip() and not line.lstrip().startswith('#')]
    for number, line in commands:
        if prompt.search(line) and (len(commands) > 1 or line.rstrip().endswith(('\\', '`'))):
            yield number, 'put the interactive command on its own line in a separate block'
