"""Build configurations with named accounts for the disposable authenticated test stack."""
import json
import os
import subprocess

accounts = []
for role, prefix in (("estoque", "STOCK_OPERATOR"), ("expedicao", "STOCK_PICKER")):
    password = os.environ[prefix + "_PASSWORD"]
    result = subprocess.run(
        ["docker", "compose", "exec", "-T", "api", "dotnet", "LoteCerto.Api.dll", "--hash-password"],
        input=password + "\n", text=True, capture_output=True, check=True, timeout=30,
    )
    accounts.append({"username": os.environ[prefix + "_USER"], "role": role,
                     "passwordHash": result.stdout.strip()})
print(json.dumps(accounts, separators=(",", ":")))

