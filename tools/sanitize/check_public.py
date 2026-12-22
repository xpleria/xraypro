#!/usr/bin/env python3
"""Check Git-visible text for material unsuitable for a public repository."""
from __future__ import annotations

import argparse
import os
import re
import subprocess
import sys
import tomllib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RULES = {
    'snowflake': r'(?<!\d)\d{17,20}(?!\d)',
    'token': r'sk-[A-Za-z0-9_-]{20,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]+|xox[abposr]-[A-Za-z0-9-]+|AKIA[0-9A-Z]{16}|[MN][A-Za-z\d]{23,25}\.[\w-]{6}\.[\w-]{27,}|-----BEGIN [A-Z ]*PRIVATE KEY-----|Bearer [A-Za-z0-9._-]{20,}',
    'query-secret': r'[?&](?:key|token|api_key|apikey|access_token|secret|sig)=(?!<[A-Z_]+>)[^&\s]{8,}',
    'email': r'(?<![\w.+-])[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}',
    'local-path': r'[A-Za-z]:[\\/](?:Users|Desk)(?:[\\/]|\b)|/c/' + r'Users/|/home/' + r'[^/\s]+/',
}
COMPILED = {name: re.compile(pattern, re.IGNORECASE if name in ('query-secret', 'local-path') else 0) for name, pattern in RULES.items()}


def forbidden(path: Path) -> bool:
    name = path.name.lower()
    parts = tuple(p.lower() for p in path.parts)
    test_config = len(parts) >= 4 and parts[-4:-1] == ('tools', 'sanitize', 'tests')
    return name == '.env' or name.endswith(('.env', '.pem', '.key')) or name == 'auth.json' or (name == 'config.yaml' and not test_config)


def read_map(root: Path) -> dict:
    path = root / '.local' / 'sanitize-map.toml'
    if not path.exists():
        return {}
    with path.open('rb') as stream:
        return tomllib.load(stream)


def allowances(root: Path):
    path = root / 'tools' / 'sanitize' / 'allowlist.txt'
    entries = []
    if path.exists():
        for number, line in enumerate(path.read_text(encoding='utf-8').splitlines(), 1):
            if not line.strip() or line.lstrip().startswith('#'):
                continue
            item, separator, justification = line.partition('  # ')
            if not separator or not justification.strip() or ':' not in item:
                raise ValueError(f'invalid allowlist entry at line {number}')
            filename, pattern = item.split(':', 1)
            entries.append((filename, re.compile(pattern)))
    return entries


def deny_words(root: Path) -> list:
    """Denylist values: the gitignored local map plus the CI secret XRAYPRO_DENYLIST (one value per line)."""
    deny = read_map(root).get('deny', {})
    words = [str(value) for value in (deny.values() if isinstance(deny, dict) else deny) if value]
    words += [line.strip() for line in os.environ.get('XRAYPRO_DENYLIST', '').splitlines() if line.strip()]
    return list(dict.fromkeys(words))


def history_allowances(root: Path) -> set:
    """Accepted old-blob findings, matched as blob:line:rule. Each entry needs a justification."""
    path = root / 'tools' / 'sanitize' / 'history-allowlist.txt'
    entries = set()
    if path.exists():
        for number, line in enumerate(path.read_text(encoding='utf-8').splitlines(), 1):
            if not line.strip() or line.lstrip().startswith('#'):
                continue
            item, separator, justification = line.partition('  # ')
            parts = item.strip().split(':')
            if not separator or not justification.strip() or len(parts) != 3 or not re.fullmatch(r'[0-9a-f]{40}', parts[0]):
                raise ValueError(f'invalid history allowlist entry at line {number}')
            entries.add(item.strip())
    return entries


def check(paths, root=ROOT):
    root = Path(root).resolve()
    allow = allowances(root)
    words = deny_words(root)
    failed = False
    count = 0
    for item in paths:
        path = Path(item)
        path = path if path.is_absolute() else root / path
        try:
            relative = path.relative_to(root).as_posix()
        except ValueError:
            print('outside repository: [masked]')
            failed = True
            continue
        if forbidden(Path(relative)):
            print(f'{relative}:1:forbidden-name: [masked]')
            failed = True
        try:
            data = path.read_bytes()
        except OSError:
            print(f'{relative}:1:unreadable: [masked]')
            failed = True
            continue
        if b'\0' in data:
            continue
        try:
            text = data.decode('utf-8')
        except UnicodeDecodeError:
            continue
        count += 1
        lines = text.splitlines()
        if path.suffix.lower() == '.md':
            matches = []
            for number, line in enumerate(lines[:20], 1):
                if line.startswith('## '):
                    break
                match = re.fullmatch(r'classification:\s*\[(.*)\]\s*', line)
                if match:
                    matches.append((number, match.group(1)))
            if not matches:
                print(f'{relative}:1: classification missing')
                failed = True
            elif len(matches) > 1:
                print(f'{relative}:{matches[1][0]}: multiple classification lines')
                failed = True
            else:
                number, raw = matches[0]
                labels = [label.strip() for label in raw.split(',')]
                for label in labels:
                    if label not in {'ATTN-PUBLIC', 'ATTN-PROTECTED', 'ATTN-PRIVATE', 'ATTN-CRITICAL'}:
                        print(f'{relative}:{number}: unknown label {label}')
                        failed = True
                if set(labels) != {'ATTN-PUBLIC'}:
                    print(f'{relative}:{number}: not publishable: [{", ".join(labels)}]')
                    failed = True
        for number, line in enumerate(lines, 1):
            for name, pattern in COMPILED.items():
                for match in pattern.finditer(line):
                    value = match.group()
                    if name == 'email' and value.lower().endswith('@users.noreply.github.com'):
                        continue
                    if any(filename == relative and regex.search(value) for filename, regex in allow):
                        continue
                    print(f'{relative}:{number}:{name}: [masked]')
                    failed = True
            for word in words:
                if word in line and not any(filename == relative and regex.search(word) for filename, regex in allow):
                    print(f'{relative}:{number}:deny: [masked]')
                    failed = True
    if not failed:
        print(f'public gate: OK ({count} files)')
    return int(failed)


def check_history(root=ROOT):
    root = Path(root).resolve()
    def git(*args):
        return subprocess.run(['git', *args], cwd=root, check=True, stdout=subprocess.PIPE).stdout

    commits = git('rev-list', '--all').decode('ascii').splitlines()
    words = deny_words(root)
    seen = {}
    findings = 0
    accepted = history_allowances(root)
    used = set()
    for commit in commits:
        entries = git('ls-tree', '-rz', '--full-tree', commit).split(b'\0')
        for entry in entries:
            if not entry:
                continue
            metadata, raw_path = entry.split(b'\t', 1)
            mode, kind, sha = metadata.split()
            if kind != b'blob':
                continue
            path = raw_path.decode('utf-8', 'replace')
            if forbidden(Path(path)):
                print(f'{commit}:{path}:0:forbidden-name: [masked]')
                findings += 1
            seen.setdefault(sha.decode('ascii'), (commit, path))

    if seen:
        result = subprocess.run(['git', 'cat-file', '--batch'], cwd=root, check=True,
                                input=('\n'.join(seen) + '\n').encode('ascii'), stdout=subprocess.PIPE).stdout
        from io import BytesIO
        stream = BytesIO(result)
        for sha, (commit, path) in seen.items():
            header = stream.readline().split()
            if len(header) != 3 or header[0].decode('ascii') != sha or header[1] != b'blob':
                raise ValueError('unexpected git cat-file output')
            data = stream.read(int(header[2]))
            if stream.read(1) != b'\n':
                raise ValueError('truncated git cat-file output')
            if b'\0' in data:
                continue
            try:
                lines = data.decode('utf-8').splitlines()
            except UnicodeDecodeError:
                continue
            for number, line in enumerate(lines, 1):
                for name, pattern in COMPILED.items():
                    for match in pattern.finditer(line):
                        if name == 'email' and match.group().lower().endswith('@users.noreply.github.com'):
                            continue
                        key = f'{sha}:{number}:{name}'
                        if key in accepted:
                            used.add(key)
                            continue
                        print(f'{commit}:{path}:{number}:{name}: [masked] (blob {sha})')
                        findings += 1
                for word in words:
                    if word in line:
                        key = f'{sha}:{number}:deny'
                        if key in accepted:
                            used.add(key)
                            continue
                        print(f'{commit}:{path}:{number}:deny: [masked] (blob {sha})')
                        findings += 1
    if commits:
        emails = sorted(set(git('log', '--all', '--format=%ae%n%ce').decode('utf-8', 'replace').splitlines()))
        for email in emails:
            if email.lower().endswith('@users.noreply.github.com'):
                print(f'history email: {email}')
            else:
                print('history email: non-noreply [masked]')
                findings += 1
    for key in sorted(accepted - used):
        if key.endswith(':deny') and not words:
            continue  # no denylist available (e.g. CI before the secret is set): cannot judge
        print(f'history allowlist: stale entry {key}')
        findings += 1
    print(f'history scan: {len(commits)} commits, {len(seen)} unique blobs, {findings} findings, {len(used)} accepted')
    return int(bool(findings))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--paths', nargs='+')
    parser.add_argument('--history', action='store_true', help='scan all refs; classification is not checked in history')
    args = parser.parse_args()
    if args.history and args.paths:
        parser.error('--history cannot be combined with --paths')
    try:
        if args.history:
            return check_history()
        if args.paths is None:
            result = subprocess.run(['git', 'ls-files', '-z', '--cached', '--others', '--exclude-standard'], cwd=ROOT, check=True, stdout=subprocess.PIPE)
            paths = [p.decode('utf-8') for p in result.stdout.split(b'\0') if p]
        else:
            paths = args.paths
        return check(dict.fromkeys(paths))
    except (OSError, ValueError, re.error, subprocess.CalledProcessError, tomllib.TOMLDecodeError) as error:
        print(f'public gate error: {type(error).__name__}', file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
