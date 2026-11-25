"""Create the private SeaweedFS policy and matching Compose variables for one stand."""
import argparse
import json
import os
from pathlib import Path
import secrets
import tempfile


def write_private(path, text):
    with path.open("x", encoding="utf-8") as output:
        output.write(text)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("parent", type=Path, help="existing directory outside the source tree")
    args = parser.parse_args()
    os.umask(0o077)
    folder = Path(tempfile.mkdtemp(prefix="alfa-storage-", dir=args.parent.resolve()))
    access = "alfa-" + secrets.token_hex(10)
    secret = secrets.token_urlsafe(32)
    policy = folder / "policy.json"
    write_private(policy, json.dumps({"identities": [{
        "name": "documents", "credentials": [{"accessKey": access, "secretKey": secret}],
        "actions": ["Read:documents", "Write:documents", "List:documents"]
    }]}, indent=2) + "\n")
    env = folder / "storage.env"
    # Compose accepts a single-quoted literal path. Generated credentials are URL-safe.
    quoted = str(policy).replace("'", "\\'")
    write_private(env, f"STORAGE_POLICY_FILE='{quoted}'\nSTORAGE_ACCESS_KEY={access}\nSTORAGE_SECRET_KEY={secret}\n")
    print(env)


if __name__ == "__main__":
    main()
