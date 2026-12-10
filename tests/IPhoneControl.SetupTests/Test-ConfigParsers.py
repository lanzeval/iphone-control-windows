"""Optional parser interoperability checks (Python 3.11+; PyYAML optional).

Build IPhoneControl.SetupTests first. No client config or phone is accessed.
"""

import json
from pathlib import Path
import shutil
import subprocess
import tomllib


project_root = Path(__file__).resolve().parents[2]
local_dotnet = project_root / ".tools" / "dotnet" / "dotnet.exe"
dotnet = str(local_dotnet) if local_dotnet.is_file() else shutil.which("dotnet")
if not dotnet:
    raise SystemExit("A .NET runtime is required to generate setup fixtures.")
test_dll = Path(__file__).resolve().parent / "bin" / "Release" / "net8.0" / "IPhoneControl.SetupTests.dll"
fixtures = json.loads(subprocess.check_output([dotnet, str(test_dll), "--config-fixtures"]))
for fixture in fixtures:
    codex = tomllib.loads(fixture["codex"])["mcp_servers"]["iphone-control"]
    assert codex["command"] == fixture["path"]
    assert codex["args"] == ["mcp"]
    claude = json.loads(fixture["claude"])["mcpServers"]["iphone-control"]
    assert claude["command"] == fixture["path"]
    assert claude["args"] == ["mcp"]
print(f"PASS: Python TOML and JSON parsers accepted all {len(fixtures)} generated paths.")

try:
    import yaml
except ImportError:
    print("SKIP: PyYAML is not installed; .NET tests validate the YAML scalar as JSON.")
else:
    for fixture in fixtures:
        hermes = yaml.safe_load(fixture["hermes"])["mcp_servers"]["iphone_control"]
        assert hermes["command"] == fixture["path"]
        assert hermes["args"] == ["mcp"]
    print(f"PASS: PyYAML accepted all {len(fixtures)} generated paths.")
