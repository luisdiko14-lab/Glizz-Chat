#!/usr/bin/env python3
"""Basic Glizz Chat diagnostics for Windows desktop installations."""
from __future__ import annotations

import os
from pathlib import Path
import platform
import sys
import urllib.error
import urllib.request


def main() -> int:
    print("Glizz Chat diagnostics")
    print(f"Python: {platform.python_version()} ({sys.executable})")
    print(f"OS: {platform.platform()}")
    data_root = Path(os.environ.get("LOCALAPPDATA", str(Path.home()))) / "GlizzChat"
    print(f"Data folder: {data_root}")
    print(f"Local database present: {(data_root / 'ServerData' / 'glizz-chat.db').exists()}")
    runtime_roots = [
        Path(os.environ.get("PROGRAMFILES(X86)", r"C:\Program Files (x86)")) / "Microsoft/EdgeWebView/Application",
        Path(os.environ.get("PROGRAMFILES", r"C:\Program Files")) / "Microsoft/EdgeWebView/Application",
        Path(os.environ.get("LOCALAPPDATA", str(Path.home()))) / "Microsoft/EdgeWebView/Application",
    ]
    webview_exists = any(
        root.exists() and any(path.is_dir() for path in root.iterdir())
        for root in runtime_roots
    )
    print(f"WebView2 runtime detected: {webview_exists}")
    try:
        with urllib.request.urlopen("http://127.0.0.1:5080/health", timeout=3) as response:
            print(f"Local chat server: HTTP {response.status}")
            print(response.read(300).decode("utf-8", errors="replace"))
            return 0 if response.status == 200 else 1
    except (urllib.error.URLError, TimeoutError) as exc:
        print(f"Local chat server is not reachable: {exc}")
        print("Start Glizz Chat once, or set the server URL in app settings.")
        return 1


if __name__ == "__main__":
    raise SystemExit(main())