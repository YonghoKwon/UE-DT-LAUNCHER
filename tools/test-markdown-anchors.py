import unittest
from pathlib import Path

from ci_text import configure_console
from markdown_anchors import anchors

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

if __name__=='__main__':unittest.main()
