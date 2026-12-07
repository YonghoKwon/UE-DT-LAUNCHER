import unittest
from pathlib import Path

from ci_text import configure_console
from markdown_anchors import anchors
from markdown_shell_blocks import shell_block_errors

configure_console()


class AnchorTests(unittest.TestCase):
    def test_korean_inline_markup_duplicate_and_explicit_anchors(self):
        values=anchors('# 현재 **GUI** 수용 체크리스트\n## 같은 제목\n## 같은 제목\n<a id="legacy"></a>\n```text\n# 코드 제목\n```')
        self.assertIn('현재-gui-수용-체크리스트',values);self.assertIn('같은-제목',values);self.assertIn('같은-제목-1',values)
        self.assertIn('legacy',values);self.assertNotIn('코드-제목',values)
    def test_linked_header_uses_label_not_url(self):self.assertEqual({'현재-참고-문서'},anchors('## 현재 [참고](guide.md) 문서'))

    def test_legacy_procedure_sections_still_resolve(self):
        reference = Path(__file__).resolve().parents[1] / "docs/reference"
        cases = {
            "commercial-deployment.md": "실환경-이관-체크리스트",
            "distribution-workflow.md": "선택형-서명-http-업로드",
            "feature-workflow.md": "b2-releasejson-만들기--개발-pc-powershell",
            "guide-03-launcher-usage.md": "알림-영역에서-계속-실행",
            "intranet-auth.md": "portable-pc-등록-마법사",
            "service-mode.md": "linux-사용자-소유-portable-설치",
        }
        for filename, fragment in cases.items():
            with self.subTest(filename=filename):
                self.assertIn(fragment, anchors((reference / filename).read_text(encoding="utf-8")))

    def test_gui_acceptance_anchor_keeps_candidate_checklist(self):
        path = Path(__file__).resolve().parents[1] / "docs/archive/validation/gui-acceptance-checklist.md"
        checklist = path.read_text(encoding="utf-8").partition("### 현재 GUI 수용 체크리스트")[2]
        self.assertIn("| 조합 | PASS | FAIL | NOT_RUN |", checklist)
        self.assertIn("| 사례 | 확인 기준 |", checklist)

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
