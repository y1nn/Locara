#!/usr/bin/env python3
"""Antigravity PreToolUse safety & privacy guard for the Locara repository.

Reads camelCase protojson from stdin and emits strict protojson on stdout with exit 0.
Patterns are assembled dynamically so this file stays clean under CI privacy regex checks.
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
from pathlib import Path


def _emit(decision: str, reason: str = "") -> None:
    payload: dict[str, str] = {"decision": decision}
    if reason:
        payload["reason"] = reason
    sys.stdout.write(json.dumps(payload, ensure_ascii=True) + "\n")
    sys.stdout.flush()


def _build_leak_patterns() -> list[tuple[str, re.Pattern[str]]]:
    p_win_user = r"[A-Za-z]:[/\\]" + "Users" + r"[/\\]"
    p_win_work = r"[A-Za-z]:[/\\](?:" + "test" + "|" + "projects" + r")[/\\]"
    p_win_d = r"(?:^|[\s\"'=])" + "D" + r":[/\\]"
    p_unix_home = r"(?:^|[\s\"'=])/(?:" + "Users" + "|" + "home" + r")/"
    p_sk_ant = "sk" + "-ant-[A-Za-z0-9_-]{16,}"
    p_sk = "sk" + "-[A-Za-z0-9]{16,}"
    p_aiza = "AI" + "za[0-9A-Za-z_-]{20,}"
    p_ghp = "ghp" + "_[A-Za-z0-9]{16,}"
    p_gho = "gho" + "_[A-Za-z0-9]{16,}"
    p_nfp = "nfp" + "_[A-Za-z0-9]{16,}"

    patterns: list[tuple[str, re.Pattern[str]]] = [
        ("local Windows user path", re.compile(p_win_user, re.IGNORECASE)),
        ("local workspace path", re.compile(p_win_work, re.IGNORECASE)),
        ("local D-drive path", re.compile(p_win_d, re.IGNORECASE)),
        ("local Unix home path", re.compile(p_unix_home)),
        ("Anthropic API key", re.compile(p_sk_ant)),
        ("OpenAI-style secret key", re.compile(p_sk)),
        ("Google API key", re.compile(p_aiza)),
        ("GitHub personal token", re.compile(p_ghp)),
        ("GitHub OAuth token", re.compile(p_gho)),
        ("Netlify token", re.compile(p_nfp)),
    ]

    username = (os.environ.get("USERNAME") or os.environ.get("USER") or "").strip()
    if len(username) >= 3 and username.lower() not in {"user", "admin", "runner", "root", "system"}:
        patterns.append(
            (
                "local OS username path segment",
                re.compile(r"[/\\]" + re.escape(username) + r"(?:[/\\]|$)", re.IGNORECASE),
            )
        )

    return patterns


LEAK_PATTERNS = _build_leak_patterns()

SYSTEM_DOTNET_RE = re.compile(
    r"Program\s+Files[/\\]dotnet[/\\]dotnet(?:\.exe)?\b", re.IGNORECASE
)
LEGACY_ORIGIN_RE = re.compile(r"\blegacy-origin\b", re.IGNORECASE)
GIT_FORCE_PUSH_RE = re.compile(
    r"\bgit\s+push\b[^\r\n;&|]*(?:\s--force\b|\s-f\b|\s--force-with-lease\b)",
    re.IGNORECASE,
)
GIT_PUSH_MAIN_RE = re.compile(
    r"\bgit\s+push\b[^\r\n;&|]*\s(?:origin\s+)?(?:HEAD:)?(?:refs/heads/)?main(?:\s|$)",
    re.IGNORECASE,
)
GIT_DESTRUCTIVE_RE = re.compile(
    r"\bgit\s+(?:reset\s+--hard\b|clean\s+[^\r\n;&|]*-[a-zA-Z]*f)",
    re.IGNORECASE,
)
GIT_ADD_LOCAL_RE = re.compile(
    r"\bgit\s+add\b[^\r\n;&|]*(?:^|\s|['\"])\.local(?:[/\\]|['\"\s]|$)",
    re.IGNORECASE,
)
GIT_COMMIT_RE = re.compile(r"\bgit\s+commit\b", re.IGNORECASE)
GIT_APPROVAL_RE = re.compile(
    r"(?:\bgit\s+(?:push|tag)\b|\bgh(?:\.exe)?['\"]?\s+(?:pr\s+merge|release\s+(?:create|edit|delete|upload))\b)",
    re.IGNORECASE,
)


def _find_leak(text: str) -> str | None:
    if not text:
        return None
    for label, pattern in LEAK_PATTERNS:
        if pattern.search(text):
            return label
    return None


def _resolve_repo_root(cwd: str, workspace_paths: list[str]) -> Path | None:
    candidates: list[Path] = []
    if cwd:
        candidates.append(Path(cwd))
    for wp in workspace_paths:
        if wp:
            candidates.append(Path(wp))
    # Fallback to parent of .agents/hooks/
    candidates.append(Path(__file__).resolve().parents[2])
    for cand in candidates:
        try:
            resolved = cand.resolve()
            if (resolved / ".git").exists():
                return resolved
        except OSError:
            continue
    return None


def _rel_in_repo(file_path: str, repo_root: Path | None) -> str | None:
    if not file_path or repo_root is None:
        return None
    try:
        resolved = Path(file_path).resolve()
        rel = resolved.relative_to(repo_root)
        return rel.as_posix()
    except (OSError, ValueError):
        return None


def _check_staged_before_commit(repo_root: Path | None) -> str | None:
    if repo_root is None:
        return None
    try:
        names = subprocess.run(
            ["git", "-C", str(repo_root), "diff", "--cached", "--name-only"],
            capture_output=True,
            text=True,
            timeout=5,
            check=False,
        )
        if names.returncode != 0:
            return None
        staged_files = [line.strip() for line in names.stdout.splitlines() if line.strip()]
        for sf in staged_files:
            low = sf.lower()
            if low.startswith(".local/") or low.startswith("artifacts/"):
                return f"blocked private path staged: {sf}"
        diff = subprocess.run(
            [
                "git",
                "-C",
                str(repo_root),
                "diff",
                "--cached",
                "-U0",
                "--",
                ":!.github/workflows/ci.yml",
                ":!checks/**",
            ],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=5,
            check=False,
        )
        if diff.returncode == 0:
            for line in diff.stdout.splitlines():
                if line.startswith("+") and not line.startswith("+++"):
                    hit = _find_leak(line[1:])
                    if hit:
                        return f"detected {hit} in staged diff"
    except (OSError, subprocess.SubprocessError):
        return None
    return None


def _handle_run_command(args: dict, repo_root: Path | None) -> tuple[str, str]:
    cmd = str(args.get("CommandLine") or args.get("command") or "")
    if not cmd.strip():
        return ("allow", "")

    if LEGACY_ORIGIN_RE.search(cmd):
        return (
            "deny",
            "حظر تلقائي: يُمنع تمامًا التعامل مع المستودع القديم legacy-origin. (Blocked: legacy-origin is forbidden.)",
        )

    if GIT_FORCE_PUSH_RE.search(cmd):
        return (
            "deny",
            "حظر تلقائي: يُمنع الدفع القسري git push --force حمايةً لتاريخ المشروع. (Blocked: force push is disabled.)",
        )

    if GIT_PUSH_MAIN_RE.search(cmd):
        return (
            "deny",
            "حظر تلقائي: فرع main محمي ومخصص لطلبات السحب (PR) فقط ولا يجوز الدفع إليه مباشرة. (Blocked: direct push to main is forbidden.)",
        )

    if GIT_DESTRUCTIVE_RE.search(cmd):
        return (
            "deny",
            "حظر تلقائي: تم منع أمر Git مدمّر (git reset --hard أو git clean -f) لحماية تعديلاتك. (Blocked: destructive Git command.)",
        )

    if SYSTEM_DOTNET_RE.search(cmd):
        return (
            "deny",
            "حظر تلقائي: لا تستخدم dotnet النظامي في Locara؛ استخدم النسخة المقفلة الموثقة في .local/TOOLCHAIN.md. (Blocked: system dotnet.exe forbidden in Locara.)",
        )

    if GIT_ADD_LOCAL_RE.search(cmd):
        return (
            "deny",
            "حظر تلقائي: يُمنع إضافة مجلد .local/ الخاص إلى Git. (Blocked: .local/ must never be staged.)",
        )

    if GIT_COMMIT_RE.search(cmd):
        leak = _check_staged_before_commit(repo_root)
        if leak:
            return (
                "deny",
                f"حظر تلقائي للخصوصية قبل الحفظ ({leak}). أزل التسريب أولًا. (Blocked staged privacy leak: {leak}.)",
            )
        return (
            "force_ask",
            "توقف للحماية: يحاول الوكيل تنفيذ git commit لحفظ التغييرات في Git. وافق فقط إذا أذنت بذلك. (Confirmation required for git commit.)",
        )

    if GIT_APPROVAL_RE.search(cmd):
        return (
            "force_ask",
            "توقف للحماية: يحاول الوكيل الرفع إلى GitHub أو دمج PR أو نشر إصدار/وسم. وافق فقط إذا كنت تقصد ذلك. (Confirmation required for Git/GitHub publish action.)",
        )

    return ("allow", "")


def _handle_file_edit(args: dict, repo_root: Path | None) -> tuple[str, str]:
    target = str(args.get("Path") or args.get("TargetFile") or args.get("path") or "")
    rel = _rel_in_repo(target, repo_root)
    if rel is None:
        return ("allow", "")

    low = rel.lower()
    if low.startswith(".local/") or low.startswith("artifacts/"):
        return ("allow", "")

    fname = Path(rel).name.lower()
    if fname in {"packages.lock.json", "packages.windows-x64.lock.json", "global.json"}:
        return (
            "force_ask",
            f"توقف للحماية: يحاول الوكيل تعديل ملف مقفول حساس ({rel}). وافق فقط إذا كنت تقصد تحديث التبعيات أو نسخة .NET. (Confirmation required to edit {rel}.)",
        )

    if low == ".github/workflows/ci.yml" or low.startswith("checks/"):
        return ("allow", "")

    texts: list[str] = []
    for key in ("Content", "Replacement"):
        val = args.get(key)
        if isinstance(val, str):
            texts.append(val)
    edits = args.get("Edits")
    if isinstance(edits, list):
        for item in edits:
            if isinstance(item, dict) and isinstance(item.get("Replacement"), str):
                texts.append(item["Replacement"])

    combined = "\n".join(texts)
    hit = _find_leak(combined)
    if hit:
        return (
            "deny",
            f"حظر تلقائي للخصوصية: محاولة كتابة ({hit}) داخل الملف المتتبع {rel}. انقل المسارات أو البيانات الخاصة إلى .local/ فقط. (Blocked {hit} in tracked file {rel}.)",
        )

    return ("allow", "")


def main() -> int:
    try:
        raw = sys.stdin.read()
        if not raw.strip():
            _emit("allow")
            return 0
        data = json.loads(raw)
        tool_call = data.get("toolCall") or {}
        name = str(tool_call.get("name") or "").lower()
        args = tool_call.get("args") or {}
        if not isinstance(args, dict):
            _emit("allow")
            return 0

        cwd = str(data.get("cwd") or "")
        ws = data.get("workspacePaths") or []
        workspace_paths = [str(p) for p in ws if isinstance(p, str)] if isinstance(ws, list) else []
        repo_root = _resolve_repo_root(cwd, workspace_paths)

        if name == "run_command":
            decision, reason = _handle_run_command(args, repo_root)
        elif name in {"write_file", "edit_file"}:
            decision, reason = _handle_file_edit(args, repo_root)
        else:
            decision, reason = ("allow", "")

        _emit(decision, reason)
        return 0
    except Exception:
        _emit("allow")
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
