#!/usr/bin/env python3
"""Prune Jarvis MCP release directories while the caller holds the deployment lock."""

import argparse
import os
from pathlib import Path
import re
import shutil


RELEASE_ID = re.compile(r'[0-9]+\.[0-9]+\.[0-9]+-[0-9]{14}')


def is_release(path):
    return (path.is_dir() and not path.is_symlink()
            and (path / 'jarvis-mcp-server').is_file()
            and (path / 'jarvis-mcp-server.runtimeconfig.json').is_file())


def process_paths():
    for proc in Path('/proc').glob('[0-9]*'):
        for link in (proc / 'exe', proc / 'cwd', proc / 'root'):
            try:
                yield Path(os.readlink(link).removesuffix(' (deleted)'))
            except (PermissionError, ProcessLookupError, FileNotFoundError):
                continue
        try:
            with (proc / 'maps').open(errors='replace') as maps:
                for line in maps:
                    fields = line.split(maxsplit=5)
                    if len(fields) == 6 and fields[5].startswith('/'):
                        yield Path(fields[5].strip().removesuffix(' (deleted)'))
            for fd in (proc / 'fd').iterdir():
                try:
                    yield Path(os.readlink(fd).removesuffix(' (deleted)'))
                except (PermissionError, ProcessLookupError, FileNotFoundError):
                    continue
        except (PermissionError, ProcessLookupError, FileNotFoundError):
            continue


def mount_paths():
    mountinfo = Path('/proc/self/mountinfo')
    if mountinfo.is_file():
        for line in mountinfo.read_text().splitlines():
            field = line.split()[4]
            yield Path(re.sub(r'\\([0-7]{3})', lambda m: chr(int(m[1], 8)), field))


def prune(root, current, previous, dry_run):
    if root.is_symlink():
        raise ValueError('Releases directory must not be a symlink.')
    root = root.resolve(strict=True)
    keep = set()
    for entry in (current, previous):
        if entry.is_symlink():
            raise ValueError(f'Retained release must not be a symlink: {entry}')
        entry = entry.resolve(strict=True)
        if entry.parent != root or not is_release(entry):
            raise ValueError(f'Retained release is outside the managed directory or incomplete: {entry}')
        keep.add(entry)
    if len(keep) != 2:
        raise ValueError('Expected two distinct releases to retain.')

    # Inspect once under the deployment lock. An unrecognized name, mount or live path is retained.
    referenced = set()
    for path in (*process_paths(), *mount_paths()):
        if path.is_relative_to(root) and path != root:
            referenced.add(root / path.relative_to(root).parts[0])
    for path in sorted(root.iterdir()):
        if (path in keep or path in referenced or not RELEASE_ID.fullmatch(path.name)
                or not is_release(path)):
            continue
        if not dry_run:
            shutil.rmtree(path)
        print(f'{"Would prune" if dry_run else "Pruned"} Jarvis release {path.name}', flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('releases', type=Path)
    parser.add_argument('current', type=Path)
    parser.add_argument('previous', type=Path)
    parser.add_argument('--dry-run', action='store_true')
    args = parser.parse_args()
    try:
        prune(args.releases, args.current, args.previous, args.dry_run)
    except (OSError, ValueError) as error:
        parser.exit(1, f'Release retention skipped or incomplete: {error}\n')


if __name__ == '__main__':
    main()
