"""Check that a private S3 bucket has a single winner for concurrent writes."""
import argparse
import concurrent.futures
import os
import subprocess
import tempfile
import threading
import uuid
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("endpoint")
    parser.add_argument("bucket")
    parser.add_argument("--rounds", type=int, default=10)
    args = parser.parse_args()
    url = f"{args.endpoint.rstrip('/')}/{args.bucket}/acceptance/cas/{uuid.uuid4().hex}"
    # Keep secrets out of the process arguments, including on a shared development host.
    secret = os.environ["STORAGE_ACCESS_KEY"] + ":" + os.environ["STORAGE_SECRET_KEY"]
    if any(c in secret for c in '\r\n"\\'):
        raise ValueError("Use a dedicated test account with URL-safe credentials")

    def request(method, *, data=None, condition=None):
        with tempfile.TemporaryDirectory() as tmp:
            hdr, body = Path(tmp, "headers"), Path(tmp, "body")
            cmd = ["curl", "-sS", "--max-time", "15", "--aws-sigv4", "aws:amz:us-east-1:s3",
                   "-K", "-", "-X", method, "-D", str(hdr), "-o", str(body), "-w", "%{http_code}"]
            if data is not None:
                cmd.extend(["--data-binary", data])
            if condition:
                cmd.extend(["-H", condition])
            status = subprocess.check_output(cmd + [url], input=f'user = "{secret}"\n', text=True)
            headers = dict(line.lower().split(": ", 1) for line in hdr.read_text().splitlines() if ": " in line)
            return int(status), headers.get("etag"), body.read_text()

    def race(condition):
        contenders = [uuid.uuid4().hex for _ in range(8)]
        barrier = threading.Barrier(len(contenders))

        def put(value):
            barrier.wait(timeout=10)
            return request("PUT", data=value, condition=condition)[0]

        with concurrent.futures.ThreadPoolExecutor(max_workers=len(contenders)) as pool:
            statuses = list(pool.map(put, contenders))
        if statuses.count(200) != 1 or not set(statuses) <= {200, 409, 412}:
            raise RuntimeError(f"{condition.split(':')[0]}: expected one winner, got {statuses}")
        code, etag, value = request("GET")
        if code != 200 or not etag or value != contenders[statuses.index(200)]:
            raise RuntimeError("GET did not return the successful writer's value and ETag")
        return etag

    try:
        for _ in range(args.rounds):
            etag = race("If-None-Match: *")
            race("If-Match: " + etag)
            if request("PUT", data="stale writer", condition="If-Match: " + etag)[0] != 412:
                raise RuntimeError("Stale writer was accepted")
            if request("DELETE")[0] != 204:
                raise RuntimeError("Could not reset test object")
        print(f"PASS: {args.rounds} races each for If-None-Match and If-Match, eight writers per race")
    finally:
        request("DELETE")


if __name__ == "__main__":
    main()
