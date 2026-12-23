"""Assemble the release source ZIP, browser extension and checksums.

The source ZIP is defined by the committed Git tree (HEAD), not by a directory
walk or a hand-maintained allowlist. Every tracked file is published unless it
is explicitly listed in EXCLUDED_TRACKED with a reason. Packaging fails when a
tracked file is missing, modified or unsafe, or when a required part of the
release inventory is absent. Untracked files are never considered.
"""
from pathlib import Path
import argparse
import hashlib
import json
import os
import posixpath
import re
import stat
import subprocess
import sys
import urllib.parse
import xml.etree.ElementTree as ET
import zipfile

ARCHIVE_ROOT = 'alexish-archive'

# Intentionally unpublished tracked files: path -> written justification.
# Never add a file here to silence a missing-file or safety error; these are
# internal developer/acceptance materials, not build inputs or public docs.
# Entries must name a file present in the Git snapshot, otherwise the stale
# entry also fails. Published Markdown must not link to these paths.
_INTERNAL_REPORT = 'internal technical acceptance report'
_INTERNAL_SCREENSHOT = 'internal acceptance screenshot'
EXCLUDED_TRACKED = {
    'AGENTS.md': 'internal developer instructions and local paths',
    'docs/ACCEPTANCE-0.4.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-0.4.0-alpha.2.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-0.8.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-FINAL-0.7.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-FINAL-0.8.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-FIXES-0.7.0.md': 'internal technical acceptance report with local owner paths',
    'docs/ACCEPTANCE-ROUND2-0.7.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND2-0.8.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND3-0.7.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND3-0.8.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND4-0.7.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND4-0.8.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND5-0.7.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND5-0.8.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND6-0.7.0.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND6-0.8.0.md': 'internal technical acceptance report with local paths',
    'docs/ACCEPTANCE-ROUND7-0.7.1.md': 'internal technical acceptance report with local paths',
    'docs/ACCEPTANCE-ROUND7-0.8.1.md': _INTERNAL_REPORT,
    'docs/ACCEPTANCE-ROUND8-0.8.2.md': _INTERNAL_REPORT,
    'docs/INTEGRATION-0.9.0.md': 'internal localization integration report',
    'docs/LOCALE-0.9.0.md': 'internal localization integration report',
    'docs/OPERATIONS-REPORT-0.7.0.md': 'internal implementation report',
    'docs/OWNER-REQUIREMENTS-MATRIX.md': 'internal owner requirements and acceptance matrix',
    'docs/WORKSPACE-IMPLEMENTATION.md': 'internal implementation log and acceptance notes',
    'docs/screenshots/0.8.0/01-general.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/02-appearance.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/03-storage.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/04-import.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/05-backup.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/06-models.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/07-connections.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/08-categories.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/09-tasks.png': _INTERNAL_SCREENSHOT,
    'docs/screenshots/0.8.0/10-about.png': _INTERNAL_SCREENSHOT,
}

# Minimum release inventory. This is a guard against an accidentally incomplete
# Git snapshot (for example a dropped integrations directory), NOT an inclusion
# filter: every other tracked file is still published automatically.
REQUIRED_PATHS = (
    '.github/workflows/windows.yml',
    '.gitattributes',
    '.gitignore',
    'LICENSE',
    'README.md',
    'README.en.md',
    'RELEASE-NOTES.md',
    'THIRD-PARTY-NOTICES.md',
    'docs/ARCHITECTURE.md',
    'docs/DSH.md',
    'docs/LOCALIZATION-NATIVE.md',
    'docs/RELEASE-PACKAGING.md',
    'docs/SETUP.md',
    'docs/UPDATES.md',
    'docs/showcase/chats-en.png',
    'docs/showcase/chats-ru.png',
    'extension/collection-policy.mjs',
    'extension/locale.mjs',
    'extension/manifest.json',
    'extension/_locales/ar/messages.json',
    'extension/_locales/de/messages.json',
    'extension/_locales/en/messages.json',
    'extension/_locales/es/messages.json',
    'extension/_locales/fr/messages.json',
    'extension/_locales/ja/messages.json',
    'extension/_locales/ko/messages.json',
    'extension/_locales/pt_BR/messages.json',
    'extension/_locales/ru/messages.json',
    'extension/_locales/zh_CN/messages.json',
    'installer/archive.nsi',
    'installer/languages/ar.nsh',
    'installer/languages/de.nsh',
    'installer/languages/es.nsh',
    'installer/languages/fr.nsh',
    'installer/languages/ja.nsh',
    'installer/languages/ko.nsh',
    'installer/languages/pt-BR.nsh',
    'installer/languages/zh-CN.nsh',
    'integrations/deepseek-harness/README.md',
    'integrations/deepseek-harness/index.js',
    'integrations/deepseek-harness/package.json',
    'integrations/deepseek-harness/vendor/README.md',
    'integrations/deepseek-harness/vendor/cosmokit/LICENSE',
    'integrations/deepseek-harness/vendor/cosmokit/index.js',
    'integrations/deepseek-harness/vendor/schemastery/LICENSE',
    'integrations/deepseek-harness/vendor/schemastery/index.mjs',
    'licenses/Npgsql-LICENSE.txt',
    'licenses/NSIS-COPYING.txt',
    'scripts/build.ps1',
    'scripts/locale-coverage.mjs',
    'scripts/package.py',
    'scripts/windows-prerequisite.ps1',
    'src/Archive/Archive.csproj',
    'src/Archive/InterfaceLanguages.cs',
    'src/Archive/NativeText.cs',
    'src/Archive/Localization/native.ar.json',
    'src/Archive/Localization/native.de.json',
    'src/Archive/Localization/native.es.json',
    'src/Archive/Localization/native.fr.json',
    'src/Archive/Localization/native.ja.json',
    'src/Archive/Localization/native.ko.json',
    'src/Archive/Localization/native.pt-BR.json',
    'src/Archive/Localization/native.zh-CN.json',
    'src/Archive/wwwroot/locales/index.js',
    'src/Archive/wwwroot/locales/languages.js',
    'src/Archive/wwwroot/locales/merge.js',
    'src/Archive/wwwroot/locales/ar.js',
    'src/Archive/wwwroot/locales/de.js',
    'src/Archive/wwwroot/locales/en.js',
    'src/Archive/wwwroot/locales/es.js',
    'src/Archive/wwwroot/locales/fr.js',
    'src/Archive/wwwroot/locales/ja.js',
    'src/Archive/wwwroot/locales/ko.js',
    'src/Archive/wwwroot/locales/pt-BR.js',
    'src/Archive/wwwroot/locales/ru.js',
    'src/Archive/wwwroot/locales/zh-CN.js',
    'src/Archive/wwwroot/workspace-help.css',
    'src/Archive/wwwroot/workspace-help.js',
    'src/Archive/wwwroot/workspace-help-i18n.js',
    'src/Archive/wwwroot/workspace-help-content.js',
    'src/Archive/wwwroot/workspace-help-content-ar.js',
    'src/Archive/wwwroot/workspace-help-content-de.js',
    'src/Archive/wwwroot/workspace-help-content-en.js',
    'src/Archive/wwwroot/workspace-help-content-es.js',
    'src/Archive/wwwroot/workspace-help-content-fr.js',
    'src/Archive/wwwroot/workspace-help-content-ja.js',
    'src/Archive/wwwroot/workspace-help-content-ko.js',
    'src/Archive/wwwroot/workspace-help-content-pt-br.js',
    'src/Archive/wwwroot/workspace-help-content-ru.js',
    'src/Archive/wwwroot/workspace-help-content-zh-cn.js',
    'tests/dsh-integration.test.mjs',
    'tests/extension.test.mjs',
    'tests/extension-locale.test.mjs',
    'tests/help-content.test.mjs',
    'tests/help-ui.mjs',
    'tests/import-conflicts.test.mjs',
    'tests/import-conflicts-ui.mjs',
    'tests/installer-language.test.mjs',
    'tests/locales-0.9.0.test.mjs',
    'tests/locale-catalog.test.mjs',
    'tests/locale-ui.mjs',
    'tests/module-graph.test.mjs',
    'tests/release-1.0.0.test.mjs',
    'tests/visual-1.0.0-ui.mjs',
    'tests/updates-i18n.test.mjs',
    'tests/updates-panel-logic.test.mjs',
    'tests/updates-ui.mjs',
    'tests/Integration/LocaleIntegrationChecks.cs',
    'tests/Integration/NativeLocalizationChecks.cs',
    'tests/Integration/UpdateChecks.cs',
)

# Private, generated or build-only names that must never appear in the
# published snapshot. A tracked match is an error requiring review; untracked
# files with these names are ignored because they are not in the Git tree.
GENERATED_SEGMENTS = frozenset({
    '.git', 'bin', 'obj', 'node_modules', 'test-results', 'dist', 'data',
    'database', 'blobs', 'runtime', '__pycache__', 'backups', 'exports',
    'thumbnail-cache', 'archive-ui-qa',
})
PRIVATE_NAMES = frozenset({
    'settings.json', 'owner-open.url', 'instance.json', 'capture-summary.json',
    '.env', 'workspace-ui.json', 'viewer-browser.json', 'settings-portable.json',
    'llm-connections.json', 'setup-draft.json', 'import-watch.json',
    'import-watch.json.tmp', 'import-notice.txt', 'archive-launch.json',
    'manifest.json.incomplete', 'postgresql.conf', 'postmaster.pid',
})
FORBIDDEN_SUFFIXES = frozenset({
    '.dump', '.log', '.receipt', '.outbox', '.zip', '.7z', '.exe', '.dll',
    '.msi', '.pdb', '.dmp', '.pfx', '.p12', '.pem', '.key', '.ndjson',
    '.jsonl', '.tmp',
})


class PackagingError(RuntimeError):
    """A release package cannot be assembled from the current snapshot."""


def require(condition, message):
    if not condition:
        raise PackagingError(message)


def preview(items, limit=12):
    items = list(items)
    shown = ', '.join(items[:limit])
    return shown + (f' (+{len(items) - limit} more)' if len(items) > limit else '')


def git_blob_oid(data):
    header = b'blob ' + str(len(data)).encode('ascii') + b'\0'
    return hashlib.sha1(header + data).hexdigest()


def run_git(source, *arguments):
    command = ['git', '-C', str(source), *arguments]
    try:
        result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
    except OSError as error:
        raise PackagingError(f'Cannot run Git: {error}') from error
    if result.returncode != 0:
        detail = result.stderr.decode('utf-8', 'replace').strip()
        raise PackagingError(f'Git command failed: {" ".join(arguments)}: {detail}')
    return result.stdout


def validate_path(path):
    require(path and not path.startswith('/') and '\\' not in path and ':' not in path,
            f'Unsafe tracked path: {path!r}')
    parts = path.split('/')
    require(all(part not in ('', '.', '..') for part in parts), f'Unsafe tracked path: {path!r}')
    return parts


def unsafe_reason(path):
    parts = validate_path(path)
    for part in parts:
        if part.casefold() in GENERATED_SEGMENTS:
            return f'generated or build-only path segment {part!r}'
    name = parts[-1].casefold()
    if name in PRIVATE_NAMES or name.startswith('.archive-storage-'):
        return 'private runtime filename'
    suffix = Path(name).suffix
    if suffix in FORBIDDEN_SUFFIXES:
        return f'generated/private file type {suffix!r}'
    return None


def read_snapshot(source):
    commit = run_git(source, 'rev-parse', '--verify', 'HEAD^{commit}').decode('ascii').strip()
    raw = run_git(source, 'ls-tree', '-r', '-z', '--full-tree', commit)
    snapshot = {}
    folded = {}
    for record in raw.split(b'\0'):
        if not record:
            continue
        metadata, separator, raw_path = record.partition(b'\t')
        require(separator, 'Unexpected git ls-tree record')
        try:
            path = raw_path.decode('utf-8')
            mode, kind, oid = metadata.decode('ascii').split(' ')
        except (UnicodeDecodeError, ValueError) as error:
            raise PackagingError(f'Unreadable git ls-tree record: {error}') from error
        validate_path(path)
        require(kind == 'blob' and mode in ('100644', '100755'),
                f'Only regular files can be published; unsupported Git entry {path}: {mode} {kind}')
        key = path.casefold()
        require(key not in folded, f'Case-colliding tracked paths: {folded.get(key)} and {path}')
        folded[key] = path
        snapshot[path] = {'mode': mode, 'oid': oid}
    require(snapshot, 'The Git snapshot contains no tracked files')
    return commit, snapshot


def select_source_files(snapshot, public_snapshot=False):
    """Return the files published from the snapshot.

    The default mode requires a private development tree and excludes every
    EXCLUDED_TRACKED file. The explicit public-snapshot mode is for a clean
    export that never contained those internal files: it requires every one of
    them to be absent and excludes nothing.
    """
    require(all(isinstance(path, str) and path and isinstance(reason, str) and reason.strip()
                for path, reason in EXCLUDED_TRACKED.items()),
            'Every EXCLUDED_TRACKED entry needs a path and a written reason')
    overlap = sorted(set(REQUIRED_PATHS) & set(EXCLUDED_TRACKED))
    require(not overlap, 'Files cannot be both required and excluded: ' + preview(overlap))
    if public_snapshot:
        internal = sorted(set(EXCLUDED_TRACKED) & set(snapshot))
        require(not internal, 'A public snapshot must not track excluded internal files: '
                + preview(internal) + '. Use the default private-tree mode for this snapshot.')
        excluded = set()
    else:
        stale = sorted(set(EXCLUDED_TRACKED) - set(snapshot))
        require(not stale, 'EXCLUDED_TRACKED names files absent from the Git snapshot: ' + preview(stale)
                + '. A clean public export without internal files must be packaged with --public-snapshot.')
        excluded = set(EXCLUDED_TRACKED)
    published = sorted(set(snapshot) - excluded)
    unsafe = [f'{path} ({unsafe_reason(path)})' for path in published if unsafe_reason(path)]
    require(not unsafe, 'Private or generated files are tracked in the published snapshot: '
            + preview(unsafe) + '. Remove them from Git or add a justified EXCLUDED_TRACKED entry.')
    missing_required = sorted(set(REQUIRED_PATHS) - set(published))
    require(not missing_required, 'Required release inventory is missing from the Git snapshot: '
            + preview(missing_required))
    return published


def read_working_tree(source, snapshot, published):
    """Require the checked-out files to be the exact regular files of HEAD."""
    data = {}
    missing, non_regular, modified = [], [], []
    for path in published:
        full = source.joinpath(*path.split('/'))
        try:
            info = os.lstat(full)
        except FileNotFoundError:
            missing.append(path)
            continue
        if not stat.S_ISREG(info.st_mode):
            non_regular.append(path)
            continue
        content = full.read_bytes()
        if git_blob_oid(content) != snapshot[path]['oid']:
            modified.append(path)
            continue
        data[path] = content
    require(not missing, 'Tracked snapshot files are missing from the working tree: ' + preview(missing))
    require(not non_regular, 'Tracked snapshot paths are not regular files in the working tree: ' + preview(non_regular))
    require(not modified, 'Working tree differs from the Git snapshot; commit or restore: ' + preview(modified))
    return data


_MARKDOWN_LINK = re.compile(r'!?\[[^\]\n]*\]\(([^)\n]+)\)')
_REFERENCE_LINK = re.compile(r'^[ \t]{0,3}\[[^\]\n]+\]:[ \t]*<?([^\s>]+)>?', re.M)
_HTML_HREF = re.compile(r'(?i)\bhref[ \t]*=[ \t]*(["\'])([^"\']+)\1')


def _resolve_local_link(source_path, raw):
    raw = raw.strip()
    if raw.startswith('<') and '>' in raw:
        raw = raw[1:raw.index('>')]
    elif raw:
        raw = raw.split()[0]
    if not raw or raw.startswith(('#', '//')):
        return None
    if re.match(r'(?i)^[a-z][a-z0-9+.-]*:', raw):
        return None  # http:, https:, mailto:, data: and other URI schemes
    raw = raw.split('#', 1)[0].split('?', 1)[0]
    if not raw:
        return None
    decoded = urllib.parse.unquote(raw)
    if '\\' in decoded:
        return None
    if decoded.startswith('/'):
        return posixpath.normpath(decoded.lstrip('/'))
    return posixpath.normpath(posixpath.join(posixpath.dirname(source_path), decoded))


def validate_markdown_links(contents):
    """Reject published Markdown pointing at internal, excluded files."""
    excluded = {path.casefold() for path in EXCLUDED_TRACKED}
    offenders = []
    for source_path in sorted(contents):
        if not source_path.casefold().endswith('.md'):
            continue
        text = contents[source_path].decode('utf-8', 'replace')
        raw_targets = []
        raw_targets.extend(_MARKDOWN_LINK.findall(text))
        raw_targets.extend(_REFERENCE_LINK.findall(text))
        raw_targets.extend(match.group(2) for match in _HTML_HREF.finditer(text))
        for raw in raw_targets:
            target = _resolve_local_link(source_path, raw)
            if target is not None and target.casefold() in excluded:
                offenders.append(f'{source_path} -> {target}')
    require(not offenders, 'Published Markdown links point to excluded internal files; '
            'update or remove those links in the Git snapshot: ' + preview(sorted(set(offenders))))


def validate_installer_payload(output):
    """When build.ps1 leaves its payload beside the EXE, verify it is clean."""
    payload = output / 'payload'
    if not payload.exists():
        return
    leaked = sorted(path for path in EXCLUDED_TRACKED
                    if os.path.lexists(payload.joinpath(*path.split('/'))))
    require(not leaked, 'Installer payload contains excluded internal files: ' + preview(leaked))


def write_archive(target, members):
    """Write members [(name, bytes, mode)] and clean up a partial new ZIP."""
    require(members, f'Refusing to write an empty archive: {target.name}')
    try:
        with zipfile.ZipFile(target, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for name, content, mode in sorted(members):
                info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
                info.compress_type = zipfile.ZIP_DEFLATED
                info.create_system = 3
                info.external_attr = (mode & 0xFFFF) << 16
                z.writestr(info, content, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    except BaseException:
        if target.exists():
            target.unlink()
        raise
    verify_archive(target, {name: content for name, content, _ in members})


def verify_archive(path, expected):
    """Prove that a ZIP contains exactly the expected members and bytes."""
    with zipfile.ZipFile(path) as z:
        corrupt = z.testzip()
        require(corrupt is None, f'Corrupt ZIP member in {path.name}: {corrupt}')
        infos = z.infolist()
        require(all(not info.is_dir() for info in infos), f'Unexpected directory entry in {path.name}')
        actual = sorted(info.filename for info in infos)
        wanted = sorted(expected)
        missing = sorted(set(wanted) - set(actual))
        extra = sorted(set(actual) - set(wanted))
        require(not missing and not extra and len(actual) == len(wanted),
                f'{path.name} members differ from the Git snapshot: '
                f'missing={preview(missing)}; extra={preview(extra)}; '
                f'expected={len(wanted)}; actual={len(actual)}')
        for name in wanted:
            got = hashlib.sha256(z.read(name)).hexdigest()
            want = hashlib.sha256(expected[name]).hexdigest()
            require(got == want, f'{path.name} bytes differ from the Git snapshot: {name}')


def file_sha256(path):
    with path.open('rb') as handle:
        return hashlib.file_digest(handle, 'sha256').hexdigest()


def package(source, output, public_snapshot=False):
    source = Path(source).resolve()
    output = Path(output).resolve()
    output.mkdir(parents=True, exist_ok=True)

    version = ET.parse(source / 'src/Archive/Archive.csproj').findtext('./PropertyGroup/Version')
    require(version and re.fullmatch(r'\d+\.\d+\.\d+(?:-[a-z0-9]+(?:[.-][a-z0-9]+)*)?', version),
            'Invalid application version')
    release = version

    commit, snapshot = read_snapshot(source)
    published = select_source_files(snapshot, public_snapshot)
    contents = read_working_tree(source, snapshot, published)
    validate_markdown_links(contents)

    setup = output / f'Alexish-Archive-{release}-setup.exe'
    source_zip = output / f'Alexish-Archive-{release}-source.zip'
    extension_zip = output / f'Alexish-Archive-{release}-browser-extension.zip'
    unpacked = output / f'Alexish-Archive-{release}-browser-extension'
    checksums = output / 'SHA256.txt'
    report_path = output / 'package-verification.json'
    require(setup.exists() and stat.S_ISREG(os.lstat(setup).st_mode),
            f'Build the installer into the output directory first: {setup.name}')
    for target in (source_zip, extension_zip, unpacked, checksums, report_path):
        require(not os.path.lexists(target), f'Refusing to replace an existing package output: {target.name}')
    validate_installer_payload(output)

    source_members = [(f'{ARCHIVE_ROOT}/{path}', contents[path], int(snapshot[path]['mode'], 8))
                      for path in published]
    write_archive(source_zip, source_members)

    extension_paths = [path for path in published if path.startswith('extension/')]
    require(any(path == 'extension/collection-policy.mjs' for path in extension_paths),
            'The extension package is missing collection-policy.mjs')
    extension_members = [('extension/' + path[len('extension/'):], contents[path], 0o100644)
                         for path in extension_paths]
    write_archive(extension_zip, extension_members)
    with zipfile.ZipFile(extension_zip) as z:
        z.extractall(unpacked)  # Only safe relative extension paths verified above.

    packages = []
    for path in (setup, source_zip, extension_zip):
        packages.append({'file': path.name, 'size': path.stat().st_size, 'sha256': file_sha256(path)})
    report = {
        'version': release,
        'sourceCommit': commit,
        'sourceMode': 'public-snapshot' if public_snapshot else 'private-tree',
        'sourceFiles': len(published),
        'excludedFiles': ([{'path': path, 'reason': EXCLUDED_TRACKED[path]} for path in sorted(EXCLUDED_TRACKED)]
                          if not public_snapshot else []),
        'extensionFiles': len(extension_members),
        'zipBytesVerified': True,
        'packages': packages,
    }
    checksums.write_text(''.join(f"{p['sha256']}  {p['file']}\n" for p in packages), encoding='utf-8')
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description='Assemble the verified Alexish Archive release packages.')
    parser.add_argument('--output', required=True, help='existing directory containing the built setup EXE')
    parser.add_argument('--public-snapshot', action='store_true',
                        help='package an explicit clean public Git export that tracks none of the excluded internal files')
    args = parser.parse_args(argv)
    try:
        report = package(Path(__file__).resolve().parent.parent, args.output, public_snapshot=args.public_snapshot)
    except PackagingError as error:
        print(f'package.py: {error}', file=sys.stderr)
        return 1
    print(json.dumps(report, ensure_ascii=False))
    return 0


if __name__ == '__main__':
    sys.exit(main())
