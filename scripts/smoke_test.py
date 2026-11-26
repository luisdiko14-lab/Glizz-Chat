#!/usr/bin/env python3
"""Launch a published Glizz Chat server and exercise its authentication and community APIs."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import urllib.error
import urllib.request


class Api:
    def __init__(self, base_url: str):
        self.base_url = base_url.rstrip("/")

    def request(self, path: str, method: str = "GET", token: str | None = None,
                payload: dict | None = None) -> tuple[int, object]:
        data = json.dumps(payload).encode("utf-8") if payload is not None else None
        headers = {"Accept": "application/json"}
        if data is not None:
            headers["Content-Type"] = "application/json"
        if token:
            headers["Authorization"] = f"Bearer {token}"
        request = urllib.request.Request(
            self.base_url + path, data=data, headers=headers, method=method
        )
        try:
            with urllib.request.urlopen(request, timeout=8) as response:
                raw = response.read().decode("utf-8")
                return response.status, json.loads(raw) if raw else None
        except urllib.error.HTTPError as error:
            raw = error.read().decode("utf-8", errors="replace")
            try:
                return error.code, json.loads(raw) if raw else None
            except json.JSONDecodeError:
                return error.code, raw


def require(condition: bool, message: str) -> None:
    if not condition:
        raise RuntimeError(message)


def wait_for_health(api: Api, process: subprocess.Popen[bytes]) -> None:
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError(f"Server exited early with code {process.returncode}.")
        try:
            code, body = api.request("/health")
            if code == 200 and isinstance(body, dict) and body.get("status") == "ok":
                return
        except (OSError, TimeoutError):
            pass
        time.sleep(0.35)
    raise TimeoutError("The published Glizz Chat server did not become healthy in 30 seconds.")


def exercise(api: Api) -> tuple[str, str]:
    status, owner_auth = api.request(
        "/api/auth/register", "POST",
        payload={"username": "SmokeOwner", "email": "smoke-owner@example.invalid",
                 "password": "Testing-Only-Password-2026"}
    )
    require(status == 200, f"Owner registration failed: HTTP {status} {owner_auth}")
    owner_token = owner_auth["token"]
    owner_id = owner_auth["user"]["id"]

    status, member_auth = api.request(
        "/api/auth/register", "POST",
        payload={"username": "SmokeMember", "email": "smoke-member@example.invalid",
                 "password": "Testing-Only-Password-2026"}
    )
    require(status == 200, f"Member registration failed: HTTP {status} {member_auth}")
    member_token = member_auth["token"]
    member_id = member_auth["user"]["id"]

    status, server = api.request(
        "/api/servers", "POST", owner_token, {"name": "Smoke Community"}
    )
    require(status == 200, f"Server creation failed: HTTP {status} {server}")
    server_id, invite_code = server["id"], server["inviteCode"]

    status, _ = api.request(
        "/api/servers/join", "POST", member_token, {"inviteCode": invite_code}
    )
    require(status == 200, f"Joining with invite code failed: HTTP {status}")

    status, members = api.request(f"/api/servers/{server_id}/members", token=owner_token)
    require(status == 200 and len(members) == 2, "Server member list did not contain both test accounts.")

    status, channels = api.request(f"/api/servers/{server_id}/channels", token=owner_token)
    require(status == 200 and any(item["name"] == "general" for item in channels),
            "The default general channel was not created.")

    status, denied = api.request(
        f"/api/servers/{server_id}/channels", "POST", member_token,
        {"name": "blocked-room", "type": "text"}
    )
    require(status == 403, f"Member role should not manage channels (got HTTP {status}: {denied}).")

    status, role = api.request(
        f"/api/servers/{server_id}/roles", "POST", owner_token,
        {"name": "Channel Manager", "permissions": 7, "color": "#8b8cff"}
    )
    require(status == 200, f"Owner could not create a role: HTTP {status} {role}")
    status, assigned = api.request(
        f"/api/servers/{server_id}/members/{member_id}/role", "POST", owner_token,
        {"roleId": role["id"] if isinstance(role, dict) and "id" in role else ""}
    )
    if status != 200:
        roles_status, roles = api.request(f"/api/servers/{server_id}/roles", token=owner_token)
        role_id = next((item["id"] for item in roles if item["name"] == "Channel Manager"), None)
        require(role_id is not None, "Created role was not listed.")
        status, assigned = api.request(
            f"/api/servers/{server_id}/members/{member_id}/role", "POST", owner_token,
            {"roleId": role_id}
        )
    require(status == 200, f"Assigning a role failed: HTTP {status} {assigned}")

    status, new_channel = api.request(
        f"/api/servers/{server_id}/channels", "POST", member_token,
        {"name": "member-room", "type": "text"}
    )
    require(status == 200, f"Assigned channel-manager role did not grant permission: HTTP {status}")

    status, conversation = api.request(
        "/api/conversations", "POST", owner_token,
        {"name": "Smoke Group", "usernames": ["SmokeMember"]}
    )
    require(status == 200, f"Group conversation creation failed: HTTP {status} {conversation}")
    conversation_id = conversation["id"]
    status, peers = api.request(
        f"/api/conversations/{conversation_id}/members", token=owner_token
    )
    require(status == 200 and any(item["id"] == member_id for item in peers),
            "Group conversation member lookup did not return the invited user.")

    status, history = api.request(
        f"/api/messages/conversation/{conversation_id}", token=member_token
    )
    require(status == 200 and history == [], "New conversation should have an empty message history.")

    status, _ = api.request("/api/auth/me")
    require(status == 401, "Unauthenticated account endpoint did not reject the request.")
    return owner_token, server_id


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--server", required=True, type=Path)
    args = parser.parse_args()
    server_path = args.server.resolve()
    if not server_path.is_file():
        raise SystemExit(f"Published server executable not found: {server_path}")

    with tempfile.TemporaryDirectory(prefix="glizz-smoke-") as temp_dir:
        env = os.environ.copy()
        env["GLIZZ_DATA_PATH"] = str(Path(temp_dir) / "server-data")
        env["ASPNETCORE_URLS"] = "http://127.0.0.1:5081"
        process = subprocess.Popen(
            [str(server_path)],
            cwd=str(server_path.parent),
            env=env,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.STDOUT,
        )
        api = Api("http://127.0.0.1:5081")
        try:
            wait_for_health(api, process)
            token, server_id = exercise(api)
            print("Glizz Chat API smoke test: registration, login tokens, servers, invites, roles,")
            print("permission denial/grant, channels, group membership and history all passed.")
            process.terminate()
            process.wait(timeout=10)

            process = subprocess.Popen(
                [str(server_path)], cwd=str(server_path.parent), env=env,
                stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT
            )
            wait_for_health(api, process)
            status, user = api.request("/api/auth/me", token=token)
            require(status == 200, "Stored signing key did not validate a token after server restart.")
            status, channels = api.request(f"/api/servers/{server_id}/channels", token=token)
            require(status == 200 and len(channels) >= 3,
                    "SQLite server/channel data did not persist across a restart.")
            print("Glizz Chat persistence smoke test: signing key, account and SQLite data survived restart.")
            return 0
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=5)


if __name__ == "__main__":
    raise SystemExit(main())
