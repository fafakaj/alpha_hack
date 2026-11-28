import unittest
from uuid import UUID

from reader import catalog, run


class FormatTests(unittest.TestCase):
    def test_each_format_uses_its_registered_tool_for_one_version(self):
        skills = catalog()
        tools = {"pdf": "read_pdf", "jpeg": "read_jpeg", "png": "read_png",
                 "csv": "read_statement_csv", "1c": "read_statement_1c"}
        self.assertEqual(skills.keys(), tools.keys())
        for fmt, tool in tools.items():
            job = {"source": str(UUID(int=23)), "version": 3, "format": fmt}
            for status in ("Complete", "Partial", "Rejected"):
                with self.subTest(fmt=fmt, status=status):
                    def invoke(command):
                        self.assertEqual(command, {"tool": tool, "source": job["source"], "version": 3})
                        return {"status": status}
                    result = run(job, skills, invoke)
                    self.assertEqual(bool(result["nextStep"]), status != "Complete")

    def test_unknown_format_and_version_do_not_call_a_tool(self):
        skills = catalog()
        for fmt, version in [("text", 1), ("pdf", 0)]:
            with self.assertRaises((KeyError, ValueError)):
                run({"source": str(UUID(int=1)), "version": version, "format": fmt}, skills, self.fail)
