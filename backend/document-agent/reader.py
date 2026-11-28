"""One authorized format tool per job. The API owns the file and performs the local read."""
import json
import sys
from pathlib import Path
from uuid import UUID

from deepagents.backends.filesystem import FilesystemBackend
from deepagents.middleware.skills import SkillsMiddleware
from langchain_core.tools import StructuredTool


def catalog():
    backend = FilesystemBackend(root_dir=Path(__file__).parent, virtual_mode=True)
    middleware = SkillsMiddleware(backend=backend, sources=["/skills/"])
    discovery = middleware.before_agent({}, None, {})
    if discovery["skills_load_errors"]:
        raise ValueError("skill catalog unavailable")
    return {skill["metadata"]["format"]: skill for skill in discovery["skills_metadata"]}


def exchange(message):
    print(json.dumps(message), flush=True)
    line = sys.stdin.buffer.readline(4097)
    if not line.endswith(b"\n") or len(line) > 4096:
        raise ValueError("invalid packet size")
    return json.loads(line)


def run(job, skills, call):
    source = str(UUID(job["source"]))
    version = job["version"]
    if type(version) is not int or version < 1:
        raise ValueError("invalid version")
    skill = skills[job["format"]]
    tool_name, = skill["allowed_tools"]

    def read(source_id: str, revision: int):
        if source_id != source or revision != version:
            raise ValueError("invalid document reference")
        return call({"tool": tool_name, "source": source_id, "version": revision})

    tool = StructuredTool.from_function(read, name=tool_name, description=skill["description"])
    result = tool.invoke({"source_id": source, "revision": version})
    if result["status"] not in {"Complete", "Partial", "Rejected"}:
        raise ValueError("unknown parser status")
    return {"source": source, "version": version, "skill": skill["name"],
            "nextStep": skill["metadata"]["replacement"] if result["status"] != "Complete" else ""}


if __name__ == "__main__":
    job = json.loads(sys.stdin.buffer.readline(1024))
    print(json.dumps(run(job, catalog(), exchange), ensure_ascii=False), flush=True)
