"""Check every layer, including overwritten files, before the disposable cluster starts."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tarfile

bases = {
    "api": "mcr.microsoft.com/dotnet/aspnet:10.0.16-noble@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784",
    "web": "public.ecr.aws/docker/library/nginx:stable-alpine@sha256:83cc137be6094da4a311e2882a048eb15d463ff06250f4c05dd611d27468bdce",
}
allowed = {
    "api": r"app/(?:[\w.-]+/)*[\w.-]+\.dll|app/(?:OpenNexusApi\.(deps|runtimeconfig)|appsettings)\.json|opennexus/(pair|migrate\.sql)",
    "web": r"etc/nginx/nginx\.conf|srv/web/(index\.html|(main|chunk)-[\w-]+\.js|styles-[\w-]+\.css)",
}
fixed = {
    "app/appsettings.json": "92d03847044004ce00b8e1bf8dc34d3ad0817c40aee1d96baa461b6ba42dba4b",
    "etc/nginx/nginx.conf": "0a6849a94b4c4f9a1bd17e3a41511da2b98e3382f5cd95d638e8b05e18184637",
    "opennexus/migrate.sql": "f3c37483f29579e3383e7d1650e2dd8e96ae658df91668892b26bed0f2d1915f",
}


def scan(content):
    if re.search(rb"BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY|gh[pousr]_[A-Za-z0-9]{30}|github_pat_|crm-demo\.avero-ui\.org", content):
        raise ValueError("Unexpected credential marker or staging host")


seen = set()
for name, base in bases.items():
    root = Path(sys.argv[1]) / name
    manifest = json.loads((root / "manifest.json").read_bytes())
    config = json.loads((root / manifest["config"]["digest"].split(":")[1]).read_bytes())
    scan(json.dumps([manifest, config]).encode())
    subprocess.run(["docker", "pull", base], check=True, stdout=subprocess.DEVNULL)
    original = json.loads(subprocess.check_output(["docker", "image", "inspect", base]))[0]
    inherited = original["RootFS"]["Layers"]
    ids = config["rootfs"]["diff_ids"]
    if ids[:len(inherited)] != inherited or len(ids) != len(manifest["layers"]):
        raise ValueError("Unexpected base layers")
    for key in ("Env", "Labels"):
        if (config["config"].get(key) or []) != (original["Config"].get(key) or []):
            raise ValueError(f"Unexpected {key}")
    for layer in manifest["layers"][len(inherited):]:
        with tarfile.open(root / layer["digest"].split(":")[1]) as archive:
            for entry in archive:
                if entry.isdir():
                    continue
                if not entry.isfile() or not re.fullmatch(allowed[name], entry.name):
                    raise ValueError(f"Unexpected {name} layer member: {entry.name}")
                data = archive.extractfile(entry).read()
                scan(data)
                if entry.name in fixed and hashlib.sha256(data).hexdigest() != fixed[entry.name]:
                    raise ValueError(f"Unreviewed content: {entry.name}")
                seen.add(entry.name)
    print(f"{name}: checked {len(inherited)} pinned base layers and {len(ids)-len(inherited)} added layers")
if not fixed.keys() <= seen:
    raise ValueError("Missing reviewed files")
