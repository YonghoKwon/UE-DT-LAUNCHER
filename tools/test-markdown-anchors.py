import unittest
from pathlib import Path

from ci_text import configure_console
from markdown_anchors import anchors
from markdown_server_commands import load_server_parser, server_command_examples
from markdown_shell_blocks import shell_block_errors

configure_console()


class AnchorTests(unittest.TestCase):
    def test_korean_inline_markup_duplicate_and_explicit_anchors(self):
        values=anchors('# 현재 **GUI** 수용 체크리스트\n## 같은 제목\n## 같은 제목\n<a id="legacy"></a>\n```text\n# 코드 제목\n```')
        self.assertIn('현재-gui-수용-체크리스트',values);self.assertIn('같은-제목',values);self.assertIn('같은-제목-1',values)
        self.assertIn('legacy',values);self.assertNotIn('코드-제목',values)
    def test_linked_header_uses_label_not_url(self):self.assertEqual({'현재-참고-문서'},anchors('## 현재 [참고](guide.md) 문서'))

    def test_current_procedure_sections_resolve(self):
        docs = Path(__file__).resolve().parents[1] / "docs"
        cases = (
            ("operations/operational-acceptance.md", "gui-수용-체크리스트"),
            ("operations/server.md", "3d-앱-게시와-승격"),
            ("operations/release.md", "패키지-준비"),
            ("clients/windows.md", "알림-영역"),
            ("clients/windows.md", "등록이-거절된-경우"),
            ("clients/linux.md", "설치와-실행"),
            ("operations/company-update-guide.md", "서버-한-줄-반영"),
        )
        for filename, fragment in cases:
            with self.subTest(filename=filename):
                path = docs / filename
                self.assertIn(fragment, anchors(path.read_text(encoding="utf-8")))

    def test_gui_acceptance_anchor_keeps_candidate_checklist(self):
        path = Path(__file__).resolve().parents[1] / "docs/operations/operational-acceptance.md"
        checklist = path.read_text(encoding="utf-8").partition("## GUI 수용 체크리스트")[2]
        self.assertIn("| 조합 | PASS | FAIL | NOT_RUN |", checklist)
        self.assertIn("| 사례 | 확인 기준 |", checklist)


class ServerCommandExamplesTests(unittest.TestCase):
    def test_scans_inline_commands_and_shell_lines(self):
        body = (
            'Run `uedt-server init --code <승인 코드>` using `tools/uedt-server`.\n'
            '```bash\n'
            'command -v uedt-server\n'
            'su - operator && ~/bin/uedt-server init apply \\\n'
            '  --version <승인 버전>\n'
            'uedt-server log clean --keep <개수>\n'
            '```\n'
        )
        self.assertEqual(list(server_command_examples(body)), [
            (1, ["init", "--code", "0123456789abcdef"]),
            (4, ["init", "apply", "--version", "1.2.3"]),
            (6, ["log", "clean", "--keep", "20"]),
        ])

    def test_product_parser_rejects_missing_option_values_and_unknown_actions(self):
        root = Path(__file__).resolve().parents[1]
        check = load_server_parser(root / "packaging/linux/dt-setup/tools/uedt-server")
        for command, expected in (
            (["init", "--code"], 2),
            (["init", "--code", "0123456789abcdef"], 0),
            (["init", "apply", "--version", "1.2.3"], 0),
            (["init", "verify", "--version", "1.2.3"], 0),
            (["init", "bogus"], 2),
            (["app", "intake", "-help"], 0),
            (["log", "clean", "--keep", "20"], 0),
        ):
            with self.subTest(command=command):
                status, detail = check(command)
                self.assertEqual(expected, status, detail)


class ShellBlockTests(unittest.TestCase):
    def test_heredoc_followed_by_prompt_in_numbered_list(self):
        block = ("1. Server setup\n\n   ~~~bash\n   cat <<'EOF'\n   value=example\n"
                 "   EOF\n   sudo dnf install example\n   echo done\n   ~~~")
        self.assertEqual([7], [line for line, _ in shell_block_errors(block)])

    def test_nested_heredoc_dedent_preserves_tabs_for_dash_heredoc(self):
        block = ("10. Server setup\n\n \t~~~bash\n   \tcat <<-'EOF'\n \t\tvalue=example\n"
                 "   \t\tEOF\n \tsudo dnf install example\n   \techo done\n \t~~~")
        self.assertEqual([7], [line for line, _ in shell_block_errors(block)])

    def test_fence_dedent_preserves_extra_indentation_in_shell_data(self):
        for excess in ('    ', ' \t'):
            with self.subTest(excess=excess):
                block = ("1. Server setup\n\n   ~~~bash\n   cat <<-'EOF'\n"
                         f"{excess}EOF\n   sudo is data\n   EOF\n   echo done\n   ~~~")
                self.assertEqual([], list(shell_block_errors(block)))

    def test_indented_pwsh_fences_keep_same_line_continuations(self):
        block = ('10. Windows setup\n\n \t~~~pwsh\n   \ttry { Do-Work }\n'
                 ' \tfinally { Reset-Work }\n \t~~~')
        self.assertEqual([5], [line for line, _ in shell_block_errors(block)])
        self.assertEqual([], list(shell_block_errors(block.replace('}\n \tfinally', '} finally'))))

    def test_powershell_continuations_stay_with_the_preceding_brace(self):
        self.assertEqual([4], [line for line, _ in shell_block_errors(
            '```PowerShell\ntry { Do-Work }\n} catch { Handle-Error }\nfinally { Reset-Work }\n```')])
        self.assertEqual([], list(shell_block_errors(
            '```powershell\ntry { Do-Work } catch { Handle-Error } finally { Reset-Work }\n```')))

    def test_prompts_get_their_own_block(self):
        for language, command in [('bash', 'read -r -p "Approval: " value'),
                                  ('bash', 'read -r value'),
                                  ('bash', 'IFS= read -r value'),
                                  ('bash', 'IFS+=":" read -r value'),
                                  ('bash', '2>/dev/null IFS=" " read -r value'),
                                  ('bash', 'read -r value </dev/tty'),
                                  ('bash', '0<"/dev/console" read -r value'),
                                  ('bash', 'read -u 3 -r value 3</dev/pts/7'),
                                  ('bash', 'read -r value </dev/stdin'),
                                  ('bash', 'read -r -p "-u3" value'),
                                  ('bash', 'read -r value 3<"$input"'),
                                  ('bash', 'sudo dnf install example'),
                                  ('bash', '"$setup" key-backup --output signing.pem'),
                                  ('powershell', '$Id = Read-Host "Approval"'),
                                  ('powershell', '$Credential = Get-Credential')]:
            with self.subTest(command=command):
                self.assertEqual([3], [line for line, _ in shell_block_errors(
                    f'~~~{language}\n# setup\n{command}\necho ready\n~~~')])
                self.assertEqual([], list(shell_block_errors(f'~~~{language}\n{command}\n~~~')))

    def test_examples_with_no_prompt(self):
        self.assertEqual([], list(shell_block_errors(
            '```bash\nwhile IFS= read -r -d "" file; do\n    echo "$file"\ndone\n```')))
        self.assertEqual([], list(shell_block_errors(
            '````text\n```bash\nssh remote\necho ready\n```\n````')))
        self.assertEqual([], list(shell_block_errors(
            '```bash\nread -r value < "$input"\nprintf x | read -r value\nprintf x |\n    read -r value\n'
            'read -u 3 -r value\nsudo -n true\necho ready\n```')))
        self.assertEqual([], list(shell_block_errors(
            "```bash\nsudo tee config <<'EOF'\nvalue=example\nEOF\n```")))
        self.assertEqual([], list(shell_block_errors(
            "```bash\nsudo tee config <<- 'EOF'\n\tsudo is data\n\tEOF\n```")))
        self.assertEqual([], list(shell_block_errors(
            "```bash\nIFS= read -r -p 'literal < /dev/tty' value < \"$input\"\necho ready\n```")))

    def test_heredoc_markers_in_comments_and_strings_do_not_hide_prompts(self):
        for line in ('echo ready # <<EOF', 'echo "<<EOF is text"', "echo '<<EOF is text'"):
            with self.subTest(line=line):
                self.assertEqual([3], [line_number for line_number, _ in shell_block_errors(
                    f'```bash\n{line}\nsudo dnf install example\necho done\n```')])

    def test_explicit_terminal_overrides_pipe_input(self):
        self.assertEqual([3], [line for line, _ in shell_block_errors(
            '```bash\nprintf x |\n    IFS= read -r value </dev/tty\necho ready\n```')])

    def test_quoted_pipe_is_not_a_read_input(self):
        self.assertEqual([3], [line for line, _ in shell_block_errors(
            "```bash\necho '|'\nIFS= read -r value\necho ready\n```")])

    def test_pwsh_requires_the_same_continuation_line(self):
        self.assertEqual([3], [line for line, _ in shell_block_errors(
            '```pwsh\ntry { Do-Work }\nfinally { Reset-Work }\n```')])


if __name__=='__main__':unittest.main()
