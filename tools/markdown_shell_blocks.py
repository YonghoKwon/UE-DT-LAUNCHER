"""Check common paste hazards in Markdown shell fences.

PowerShell checks separated catch/finally/elseif/else and Read-Host,
Get-Credential, runas and ssh prompts. Bash checks leading read and sudo,
including simple assignment/redirection prefixes, and the SSH, launcher and
server prompt commands below. Reads account for literal terminal devices,
input redirections, and simple pipelines. Unquoted here-document operators
outside comments mark data lines rather than commands.

This line-oriented heuristic does not evaluate expansions, aliases,
functions, or compound commands, or trace arbitrary file descriptors.
Use the target shell to validate complex examples.
"""

import getopt
import re
import shlex


FENCE = re.compile(r"^(?P<indent>[ \t]*)(?P<mark>`{3,}|~{3,})[ \t]*(?P<info>\S*)")
PS_CONTINUATION = re.compile(r"^\s*(?:catch|finally|elseif|else)\b", re.IGNORECASE)
PS_PROMPT = re.compile(r"\b(?:Read-Host|Get-Credential)\b|^\s*(?:runas(?:\.exe)?|ssh(?:\.exe)?)\s", re.IGNORECASE)
BASH_PROMPT = re.compile(
    r"^\s*(?:ssh|su)\s"
    r"|\s(?:key-backup|key-verify|key-restore)\s+--|^\s*\S*uedt-revoke-pc\s"
    r"|\bupdate-site\.py[\"']?\s+(?:apply|rollback)\b"
    r"|^\s*(?:\w+=\S+\s+)?\S+\s+(?:run\s+--(?!help\b)|console\s+--config)"
    r"|^\s*\S+\s+client\s+revoke\b(?![^\n]*--dry-run\b)"
)
BASH_TOKEN = re.compile(
    r"""(?P<comment>\#.*)|(?P<operator><<-|&>>|&>|[|&;<>]+)"""
    r"""|(?P<word>(?:'[^']*'|"(?:\\.|[^"\\])*"|\\.|[^\s'"\|&;<>\\])+)"""
    r"""|(?P<incomplete>['"\\].*)"""
)
BASH_ASSIGNMENT = re.compile(r'[A-Za-z_][A-Za-z_0-9]*\+?=')
BASH_LIST_OPERATOR = {';', '|', '||', '&', '&&', '|&'}
BASH_INPUT_REDIRECTION = {'<', '<<', '<<-', '<<<', '<&', '<>'}
BASH_TERMINAL = re.compile(r'/dev/(?:tty[a-zA-Z0-9]*|console|pts/\d+)')
BASH_INHERITED_INPUT = {'/dev/stdin', '/dev/fd/0', '/proc/self/fd/0', '/proc/thread-self/fd/0'}
SUBSHELL_RUN = re.compile(
    r'^\s*"\$launcher" run --no-launch --config "\$config" '
    r'(?:(?:2>&1|2>>"\$log") \| tee -a -- "\$log"|</dev/null >>"\$log" 2>&1)$'
)
GUARDED_LINUX_UPDATE = re.compile(
    r"^\(cd '[^'\n]+' &&\n(?:umask 077 &&\n)?c='[^'\n]+' &&\n"
    r'\./UeDtLauncher run --no-launch --config "\$c" && '
    r'\./UeDtLauncher run --no-launch --config "\$c" &&\n'
    r'~/bin/uedt-linux update --launcher "\$PWD/UeDtLauncher" --config "\$c"\)$'
)


def bash_tokens(line):
    return [token for token in BASH_TOKEN.finditer(line) if token.lastgroup != 'comment']


def bash_word(token):
    return shlex.split(token[0], comments=False)[0] if token.lastgroup == 'word' else token[0]


def bash_first_command(tokens):
    words = []
    inputs = {}
    index = 0
    while index < len(tokens):
        token = tokens[index]
        if token.lastgroup != 'operator':
            words.append(token)
            index += 1
            continue
        if token[0] in BASH_LIST_OPERATOR:
            break
        fd = '0'
        if words and words[-1][0].isdigit() and words[-1].end() == token.start():
            fd = words.pop()[0]
        operand = tokens[index + 1] if index + 1 < len(tokens) else None
        if token[0] in BASH_INPUT_REDIRECTION:
            inputs[fd] = (token[0], bash_word(operand) if operand is not None else '')
        index += 2
    while words and BASH_ASSIGNMENT.match(words[0][0]):
        words.pop(0)
    return [bash_word(word) for word in words], inputs


def bash_prompt(line, previous=''):
    if BASH_PROMPT.search(line):
        return True
    command, inputs = bash_first_command(bash_tokens(line))
    if not command:
        return False
    if command[0] == 'sudo':
        return command[1:2] not in (['-n'], ['--non-interactive'])
    if command[0] != 'read':
        return False

    try:
        options, _ = getopt.getopt(command[1:], 'a:d:ei:n:N:p:rst:u:')
    except getopt.GetoptError:
        options = []
    fd = '0'
    for option, value in options:
        if option == '-u' and value.isdigit():
            fd = value
    operation, source = inputs.get(fd, ('<&', fd))
    if operation in {'<', '<>'} and BASH_TERMINAL.fullmatch(source):
        return True
    if (operation, source) != ('<&', '0') and not (operation in {'<', '<>'} and source in BASH_INHERITED_INPUT):
        return False
    prior = bash_tokens(previous.rstrip().removesuffix('\\'))
    return not prior or prior[-1].lastgroup != 'operator' or prior[-1][0] not in {'|', '|&'}


def bash_command_lines(commands):
    delimiters = []
    for number, line in commands:
        if delimiters:
            delimiter, strip_tabs = delimiters[0]
            if (line.lstrip('\t') if strip_tabs else line) == delimiter:
                delimiters.pop(0)
            continue
        yield number, line
        tokens = bash_tokens(line)
        for marker, operand in zip(tokens, tokens[1:]):
            if marker.lastgroup == 'operator' and marker[0] in {'<<', '<<-'} and operand.lastgroup == 'word':
                delimiters.append((bash_word(operand), marker[0] == '<<-'))


def remove_fence_indent(line, width):
    if not width:
        return line
    column = 0
    for index, character in enumerate(line):
        if character == ' ':
            column += 1
        elif character == '\t':
            column += 4 - column % 4
        else:
            return line[index:]
        if column >= width:
            # Keep the remainder of a partially consumed tab as spaces.
            return ' ' * (column - width) + line[index + 1:]
    return ''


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
                lines.append((number, remove_fence_indent(line, indent)))
        elif fence:
            opener, language = fence['mark'], fence['info'].lower()
            indent = len(fence['indent'].expandtabs(4))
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

    if prompt is bash_prompt:
        lines = list(bash_command_lines(lines))
        # The closing parenthesis is parsed before the launcher can ask for input.
        if GUARDED_LINUX_UPDATE.fullmatch("\n".join(line for _, line in lines)):
            return
    commands = [(number, line) for number, line in lines if line.strip() and not line.lstrip().startswith('#')]
    rollout_subshell = (prompt is bash_prompt and len(commands) > 2
                         and commands[0][1] == '(' and commands[-1][1] == ')')
    guarded_start = None
    guarded_end = None
    if prompt is bash_prompt and len(commands) > 6 and commands[0][1] == '{' and \
            [line for _, line in commands[-3:]] == [') || UEDT_EXIT_CODE=$?', 'uedt_status "$UEDT_EXIT_CODE"', '} && :']:
        guarded_end = len(commands) - 3
        for index in range(guarded_end - 1):
            if commands[index][1] == 'UEDT_EXIT_CODE=0' and commands[index + 1][1] == '(':
                guarded_start = index + 1
    for index, (number, line) in enumerate(commands):
        previous = commands[index - 1][1] if index > 0 else ''
        interactive = bash_prompt(line, previous) if prompt is bash_prompt else prompt(line)
        in_guarded_subshell = guarded_start is not None and guarded_start < index < guarded_end
        if (rollout_subshell or in_guarded_subshell) and SUBSHELL_RUN.fullmatch(line):
            # Bash parses the enclosing subshell before the launcher can read a reply.
            continue
        if interactive and (len(commands) > 1 or line.rstrip().endswith(('\\', '`'))):
            yield number, 'put the interactive command on its own line in a separate block'
