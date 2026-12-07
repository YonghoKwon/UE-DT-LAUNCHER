"""Check Markdown examples for hazards when pasted into an interactive shell."""

import re
import shlex


FENCE = re.compile(r"^\s*(?P<mark>`{3,}|~{3,})\s*(?P<info>\S*)")
PS_CONTINUATION = re.compile(r"^\s*(?:catch|finally|elseif|else)\b", re.IGNORECASE)
PS_PROMPT = re.compile(r"\b(?:Read-Host|Get-Credential)\b|^\s*(?:runas(?:\.exe)?|ssh(?:\.exe)?)\s", re.IGNORECASE)
BASH_PROMPT = re.compile(
    r"^\s*ssh\s"
    r"|\s(?:key-backup|key-verify|key-restore)\s+--|^\s*\S*uedt-revoke-pc\s"
    r"|\bupdate-site\.py[\"']?\s+(?:apply|rollback)\b"
    r"|^\s*(?:\w+=\S+\s+)?\S+\s+(?:run\s+--(?!help\b)|console\s+--config)"
    r"|^\s*\S+\s+client\s+revoke\b(?![^\n]*--dry-run\b)"
)
BASH_HEREDOC = re.compile(r"(?<!<)<<-?\s*(['\"]?)([A-Za-z_]\w*)\1(?=\s|$)")


def bash_tokens(line):
    lexer = shlex.shlex(line, posix=True, punctuation_chars='|&;<>')
    lexer.whitespace_split = True
    return list(lexer)


def bash_prompt(line):
    if BASH_PROMPT.search(line):
        return True
    if not re.match(r'^\s*(?:read|sudo)\b', line):
        return False
    try:
        tokens = bash_tokens(line)
    except ValueError:
        return True
    first_command = tokens[1:]
    for index, token in enumerate(first_command):
        if token in {';', '|', '||', '&', '&&'}:
            first_command = first_command[:index]
            break
    if tokens[0] == 'sudo':
        return first_command[:1] not in (['-n'], ['--non-interactive'])
    return not any(token in {'<', '<<', '<<<', '<&', '<>'} or re.fullmatch(r'-u[1-9]\d*', token)
                   or (token == '-u' and re.fullmatch(r'[1-9]\d*', next_token))
                   for token, next_token in zip(first_command, first_command[1:] + ['']))


def is_piped_bash_read(line, previous):
    if not re.match(r'^\s*read(?:\s|$)', line):
        return False
    try:
        return bash_tokens(previous.rstrip().removesuffix('\\'))[-1:] in (['|'], ['|&'])
    except ValueError:
        return False


def bash_command_lines(commands):
    delimiter = None
    for number, line in commands:
        if delimiter is not None:
            if line.strip() == delimiter:
                delimiter = None
            continue
        yield number, line
        heredoc = BASH_HEREDOC.search(line)
        if heredoc:
            delimiter = heredoc[2]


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
    if language in {'powershell', 'ps1', 'ps', 'pwsh'}:
        prompt = PS_PROMPT.search
        for number, line in lines:
            if PS_CONTINUATION.match(line):
                yield number, 'put the PowerShell continuation on the same line as the preceding }'
    elif language in {'bash', 'sh', 'shell', 'zsh'}:
        prompt = bash_prompt
    else:
        return

    commands = [(number, line) for number, line in lines if line.strip() and not line.lstrip().startswith('#')]
    if prompt is bash_prompt:
        commands = list(bash_command_lines(commands))
    for index, (number, line) in enumerate(commands):
        if prompt is bash_prompt and index > 0 and is_piped_bash_read(line, commands[index - 1][1]):
            continue
        if prompt(line) and (len(commands) > 1 or line.rstrip().endswith(('\\', '`'))):
            yield number, 'put the interactive command on its own line in a separate block'
