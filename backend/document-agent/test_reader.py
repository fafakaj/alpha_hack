import unittest
from uuid import UUID

from reader import catalog, run


class FormatTests(unittest.TestCase):
    def test_each_format_uses_its_registered_tool_for_one_version(self):
        skills = catalog()
        tools = {"pdf": "read_pdf", "jpeg": "read_jpeg", "png": "read_png",
                 "csv": "read_statement_csv", "1c": "read_statement_1c"}
        self.assertEqual(set(skills), set(tools) | {'extract-invoice', 'extract-supply-contract'})
        for fmt, tool in tools.items():
            job = {"source": str(UUID(int=23)), "version": 3, "format": fmt}
            for status in ("Complete", "Partial", "Rejected"):
                with self.subTest(fmt=fmt, status=status):
                    def invoke(command):
                        self.assertEqual(command, {"tool": tool, "source": job["source"], "version": 3})
                        return {"status": status}
                    result = run(job, skills, invoke)
                    self.assertEqual(bool(result["nextStep"]), status != "Complete")

    def test_ambiguous_page_runs_with_only_its_skills_and_capped_model_input(self):
        sent = []
        def invoke(command):
            if "advice" in command:
                sent.append(command["advice"])
                return {"action": "review"}
            return {"status": "Partial", "pages": [{"role": "invoice", "page": 2, "issue": "missing_fields"}]}
        result = run({"source": str(UUID(int=7)), "version": 2, "format": "pdf"}, catalog(), invoke)
        self.assertEqual(len(sent), 1)
        self.assertIn("Цена единицы не заменяет итог", sent[0])
        self.assertIn("extract-invoice", sent[0])
        self.assertNotIn("extract-supply-contract", sent[0])
        self.assertLessEqual(len(sent[0].encode()) + 128, 2000)
        self.assertIn("проверьте реквизиты", result["nextStep"])
        self.assertIn("Страница 2", result["nextStep"])

    def test_technical_limit_requests_replacement_without_advice(self):
        for issue in ("text_limit", "page_pixel_limit", "total_pixel_limit", "time_limit", "foreign_buyer"):
            calls = []
            def limited(command):
                calls.append(command)
                return {"status": "Partial", "pages": [{"role": "invoice", "page": 2, "issue": issue}]}
            result = run({"source": str(UUID(int=7)), "version": 2, "format": "pdf"}, catalog(), limited)
            self.assertEqual([c.get("tool") for c in calls], ["read_pdf"])
            self.assertIn("копию", result["nextStep"])

    def test_unknown_format_and_version_do_not_call_a_tool(self):
        skills = catalog()
        for fmt, version in [("text", 1), ("pdf", 0)]:
            with self.assertRaises((KeyError, ValueError)):
                run({"source": str(UUID(int=1)), "version": version, "format": fmt}, skills, self.fail)
