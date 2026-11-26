"""Регрессия для --check: заголовок без доказательства не закрывает требование."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from scripts import traceability


class MatrixTests(unittest.TestCase):
    # verifies: J15-R1
    def test_missing_binding_or_empty_protocol_rejects_even_a_fresh_matrix(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            cards = root / "docs/jury"
            cards.mkdir(parents=True)
            for topic in range(1, 19):
                (cards / f"J{topic:02d}.md").touch()
            spec = root / "spec.md"
            spec.write_text("- **J1-R1.** Требование")
            with patch.object(traceability, "ROOT", root), patch.object(traceability, "SPEC", spec):
                card = cards / "J01.md"
                for content in ("", "### J1-R1\n\n## Следующий раздел\nПосторонний текст."):
                    card.write_text(content)
                    with self.assertRaisesRegex(ValueError, "J1-R1"):
                        traceability.render()
                card.write_text("### J1-R1\nОткройте протокол и сравните результат с эталоном.")
                self.assertIn("jury/J01.md#j1-r1", traceability.render())
