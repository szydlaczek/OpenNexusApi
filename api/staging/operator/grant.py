"""Only the temporary API pod receives the explicit one-time provisioner identity."""
import http.client
import json
from pathlib import Path
import socket
import ssl
import sys
from urllib.parse import urlencode

state = Path(sys.argv[1])
domain = sys.argv[4]
issuer = f"https://{domain}/auth/realms/opennexus"


def read(name):
    return (state / name).read_text().strip()


def run():
    tls = ssl.create_default_context(cafile=str(state / "internal.crt"))
    conn = http.client.HTTPSConnection(domain, context=tls, timeout=15)
    # A local tunnel changes only the TCP destination, preserving Host, SNI and verification.
    conn.sock = tls.wrap_socket(socket.create_connection(("127.0.0.1", 18443), 15), server_hostname=domain)
    conn.request("POST", "/auth/realms/opennexus/protocol/openid-connect/token",
                 urlencode(dict(grant_type="client_credentials", client_id="bootstrap", client_secret=read("secret"))),
                 {"Content-Type": "application/x-www-form-urlencoded"})
    token = json.load(conn.getresponse())["access_token"]

    def api(path, data=None, method="POST", expected=200):
        client = http.client.HTTPConnection("127.0.0.1", int(sys.argv[2]), timeout=15)
        client.request(method, "/api/" + path, json.dumps(data) if data else None,
                       {"Authorization": "Bearer " + token, "Content-Type": "application/json"})
        result = client.getresponse()
        if result.status != expected:
            raise SystemExit(f"Directory {method} {path.split('/')[0]} unexpected status {result.status}")
        return json.load(result) if expected < 300 else None

    tenant = dict(id=read("tenant"), name="OpenNexus Staging")
    if sys.argv[3] == "denial":
        api("tenants", tenant, expected=403)
        api("roles", method="GET", expected=403)
        print("Serving API denied provisioning and former bootstrap membership")
        return
    api("tenants", tenant, expected=201)
    role, = [r for r in api("roles", method="GET")["items"] if r["isOwner"]]
    previous, = api("memberships", method="GET")["items"]
    if (previous["issuer"], previous["subject"]) != (issuer, read("provisioner")):
        raise SystemExit("Unexpected initial identity")
    api("memberships", dict(issuer=issuer, subject=read("owner"), displayName="Staging Owner",
                            roleIds=[role["id"]]), expected=201)
    member = api("memberships/" + previous["id"], dict(isActive=False, roleIds=[],
                 expectedVersion=previous["version"]), method="PUT")
    if member["isActive"] or member["roleIds"]:
        raise SystemExit("Bootstrap role retained")


try:
    run()
except Exception:
    raise SystemExit("Private Directory setup failed") from None
