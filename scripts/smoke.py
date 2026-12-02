#!/usr/bin/env python3
"""End-to-end smoke test: real mock SOAP service + real MCP server over stdio.

Builds nothing; expects `dotnet build -c Release` to have run. Usage:
    python3 scripts/smoke.py
Exits non-zero on the first failed check.
"""
import json
import os
import subprocess
import sys
import time
import urllib.request
from datetime import date, timedelta

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PORT = os.environ.get("MOCK_PORT", "5099")
MOCK = os.path.join(ROOT, "src/GymSoft.MockApi/bin/Release/net8.0/GymSoft.MockApi.dll")
MCP = os.path.join(ROOT, "src/LegacySoapMcp/bin/Release/net8.0/legacy-soap-mcp.dll")
WSDL_URL = f"http://localhost:{PORT}/GymService.asmx?wsdl"


def check(cond, label):
    print(("PASS " if cond else "FAIL ") + label)
    if not cond:
        sys.exit(1)


def main():
    env = dict(os.environ, MOCK_PORT=PORT)
    mock = subprocess.Popen(["dotnet", MOCK], env=env, stdout=subprocess.DEVNULL)
    try:
        for _ in range(50):
            try:
                urllib.request.urlopen(WSDL_URL, timeout=1).read()
                break
            except Exception:
                time.sleep(0.2)

        mcp = subprocess.Popen(["dotnet", MCP, "--wsdl", WSDL_URL], stdin=subprocess.PIPE,
                               stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, bufsize=1)
        next_id = iter(range(1, 1000))

        def rpc(method, params=None):
            msg = {"jsonrpc": "2.0", "id": next(next_id), "method": method}
            if params is not None:
                msg["params"] = params
            mcp.stdin.write(json.dumps(msg) + "\n")
            mcp.stdin.flush()
            return json.loads(mcp.stdout.readline())

        def call(name, args):
            return rpc("tools/call", {"name": name, "arguments": args})["result"]

        init = rpc("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                  "clientInfo": {"name": "smoke", "version": "1"}})
        check(init["result"]["protocolVersion"] == "2025-06-18", "initialize negotiates protocol version")
        mcp.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")

        tools = {t["name"]: t for t in rpc("tools/list")["result"]["tools"]}
        check(len(tools) == 7, f"tools/list returns 7 tools ({sorted(tools)})")
        check(tools["book_class"]["annotations"]["destructiveHint"] is True, "book_class is marked destructive")
        check("confirm" in tools["book_class"]["inputSchema"]["properties"], "write tools get a confirm flag")
        check(tools["get_member"]["annotations"]["readOnlyHint"] is True, "get_member is read-only")

        r = call("search_members", {"query": "ana"})
        members = r["structuredContent"]["result"]
        check(not r["isError"] and len(members) == 2, "search_members returns 2 Anas")

        r = call("search_members", {"query": "carla"})
        check(isinstance(r["structuredContent"]["result"], list), "a single search hit is still a list")

        r = call("get_membership_status", {"memberId": 102})
        check(r["structuredContent"]["result"]["Status"] == "Expired", "membership status parsed into JSON")

        today = date.today().isoformat()
        classes = call("list_classes", {"date": today})["structuredContent"]["result"]
        check(len(classes) == 3, "list_classes returns today's 3 classes")
        crossfit = next(c for c in classes if c["Name"] == "CrossFit")

        r = call("book_class", {"memberId": 101, "classId": crossfit["Id"]})
        check(r["isError"] and "Not executed" in r["content"][0]["text"], "write without confirm is not executed")
        again = call("list_classes", {"date": today})["structuredContent"]["result"]
        check(next(c for c in again if c["Id"] == crossfit["Id"])["SpotsLeft"] == 1, "preview did not change data")

        r = call("book_class", {"memberId": 101, "classId": crossfit["Id"], "confirm": True})
        check(not r["isError"] and r["structuredContent"]["result"]["Status"] == "Confirmed", "confirmed booking succeeds")

        r = call("book_class", {"memberId": 103, "classId": crossfit["Id"], "confirm": True})
        check(r["isError"] and "full" in r["content"][0]["text"], "SOAP fault (class full) becomes a tool error")

        r = call("book_class", {"memberId": 102, "classId": crossfit["Id"] - 1, "confirm": True})
        check(r["isError"] and "expired" in r["content"][0]["text"], "business rule fault surfaces to the model")

        r = call("get_member", {"memberId": "abc"})
        check(r["isError"] and "integer" in r["content"][0]["text"], "invalid argument type is rejected before SOAP")

        r = call("list_classes", {"date": "12/01/2026"})
        check(r["isError"] and "YYYY-MM-DD" in r["content"][0]["text"], "bad date format is rejected")

        r = call("get_invoices", {"memberId": 101, "onlyUnpaid": True})
        inv = r["structuredContent"]["result"]
        check(len(inv) == 1 and inv[0]["Amount"] == 39.9, "invoices parse decimals and booleans")

        err = rpc("resources/list")
        check(err["error"]["code"] == -32601, "unknown method returns -32601")

        mcp.stdin.close()
        mcp.wait(timeout=10)
        audit = [json.loads(l) for l in mcp.stderr.read().splitlines() if l.startswith("{")]
        check(any(a["outcome"] == "confirmation_required" for a in audit), "audit log records confirmation gate")
        check(all("memberId" not in json.dumps(a) for a in audit), "audit log has no argument values")
        print("\nAll smoke checks passed.")
    finally:
        mock.terminate()


if __name__ == "__main__":
    main()
