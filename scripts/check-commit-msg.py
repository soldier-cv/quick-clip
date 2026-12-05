#!/usr/bin/env python3
"""校验提交首行：Conventional Commits + 描述含中文。

用法：
  check-commit-msg.py <msg-file|消息>     # commit-msg 钩子
  check-commit-msg.py --range A..B        # 批量查一段历史（CI / 推送前自查）
"""
from __future__ import annotations

import re
import subprocess
import sys

HEADER = re.compile(
    r"^(feat|fix|docs|refactor|test|chore|ci|perf|style|build|revert)"
    r"(\([a-z0-9._/-]+\))?!?: (.+)$"
)
CJK = re.compile(r"[\u4e00-\u9fff]")


def check(msg: str) -> str | None:
    lines = msg.strip().splitlines()
    if not lines:
        return "提交说明为空"
    first = lines[0].strip()
    if first.startswith("Merge ") or first.startswith("Revert "):
        return None
    m = HEADER.match(first)
    if not m:
        return (
            "首行须为 <type>(可选scope): 中文描述；"
            f"type 为 feat/fix/docs/refactor/test/chore/ci/perf 等。当前：{first!r}"
        )
    desc = m.group(3)
    if not CJK.search(desc):
        return f"描述必须含中文，禁止纯英文。当前：{desc!r}"
    if len(desc) < 2:
        return "描述过短"
    return None


def check_range(rev: str) -> int:
    out = subprocess.run(
        ["git", "log", "--format=%H%x00%B%x01", rev],
        check=True, capture_output=True, text=True,
    ).stdout
    bad = 0
    for rec in filter(str.strip, out.split("\x01")):
        sha, _, msg = rec.strip().partition("\x00")
        err = check(msg)
        if err:
            bad += 1
            print(f"{sha[:7]} {err}", file=sys.stderr)
    return 1 if bad else 0


def main(argv: list[str]) -> int:
    if len(argv) >= 3 and argv[1] == "--range":
        return check_range(argv[2])
    if len(argv) >= 2 and argv[1] != "-":
        # 参数是文件路径（git commit-msg hook）或直接是消息
        arg = argv[1]
        try:
            with open(arg, encoding="utf-8") as f:
                msg = f.read()
        except OSError:
            msg = arg
    else:
        msg = sys.stdin.read()
    err = check(msg)
    if err:
        print(f"commit-msg 检查失败：{err}", file=sys.stderr)
        print("正例：feat(server): 对齐管理路由落点", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
