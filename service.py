"""Stdlib-only Codex plugin bridge for the Windows metrics strip."""
import json
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parent
TOOLS = {"show_metrics": "显示 Codex 指标条", "metrics_status": "查看 Codex 指标条状态"}


def executable():
    local = Path(os.environ.get("LOCALAPPDATA", str(Path.home() / "AppData/Local")))
    for candidate in (local / "CodexMetricsExtension/CodexMetricsExtension.exe", ROOT / "CodexMetricsExtension.exe", ROOT / "bin" / "CodexMetricsExtension.exe"):
        if candidate.is_file():
            return candidate
    raise FileNotFoundError("请先运行 install.cmd 或 build.ps1 构建并安装指标条。")


def launch():
    exe = executable()
    subprocess.Popen([str(exe)], cwd=exe.parent, stdin=subprocess.DEVNULL,
                     stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                     creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))


def respond(message):
    method = message.get("method")
    if method == "initialize":
        return {"protocolVersion": message.get("params", {}).get("protocolVersion", "2024-11-05"),
                "capabilities": {"tools": {}}, "serverInfo": {"name": "codex-metrics", "version": "0.1.0"}}
    if method == "notifications/initialized":
        try:
            launch()
        except OSError as error:
            print(str(error), file=sys.stderr)
        return {}
    if method == "tools/list":
        return {"tools": [{"name": key, "description": value,
                           "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False}}
                          for key, value in TOOLS.items()]}
    if method == "tools/call":
        name = message.get("params", {}).get("name")
        if name not in TOOLS:
            raise LookupError("未知工具")
        if name == "show_metrics":
            launch()
            text = "已请求显示指标条；Codex 在前台时显示，托盘可选择统计会话。"
        else:
            result = subprocess.run([str(executable()), "--diagnose"], capture_output=True, text=True,
                                    encoding="utf-8", errors="replace", timeout=15,
                                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            text = result.stdout.strip() or "指标条已安装；可通过托盘菜单查看和选择统计会话。"
        return {"content": [{"type": "text", "text": text}]}
    if method == "ping":
        return {}
    raise LookupError("未知方法")


def main():
    for line in sys.stdin.buffer:
        try:
            message = json.loads(line)
            if not isinstance(message, dict) or "method" not in message:
                continue
            try:
                reply = {"jsonrpc": "2.0", "id": message.get("id"), "result": respond(message)}
            except (OSError, ValueError, LookupError, subprocess.TimeoutExpired) as error:
                reply = {"jsonrpc": "2.0", "id": message.get("id"),
                         "error": {"code": -32601 if isinstance(error, LookupError) else -32603, "message": str(error)}}
            if "id" in message:
                print(json.dumps(reply, ensure_ascii=False), flush=True)
        except (ValueError, TypeError):
            print(json.dumps({"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": "Parse error"}}), flush=True)


if __name__ == "__main__":
    main()
