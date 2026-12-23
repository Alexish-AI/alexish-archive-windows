"""Tests for scripts/package.py using only compact temporary Git repositories.

Run with: python -I tests/test_release_package.py
The project's released packages directory is never read or written; each test
builds its own synthetic snapshot and dummy setup file.
"""
from pathlib import Path
import hashlib
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parent.parent
PACKAGE_SCRIPT = ROOT / 'scripts' / 'package.py'
VERSION = '0.0.1'
sys.dont_write_bytecode = True  # Keep the worktree free of __pycache__ test artifacts.

spec = importlib.util.spec_from_file_location('alexish_package_under_test', PACKAGE_SCRIPT)
PACKAGE = importlib.util.module_from_spec(spec)
spec.loader.exec_module(PACKAGE)

EXTRA_TRACKED = (
    'integrations/deepseek-harness/lib/sync.js',
    'integrations/deepseek-harness/vendor/schemastery/package.json',
    'docs/EXTRA-GUIDE.md',
    'tests/extra-checks.cjs',
    'licenses/extra-LICENSE.txt',
)


class ReleasePackageTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='alexish-release-package-')
        self.base = Path(self.temporary.name)
        self.repo = self.base / 'source'
        self.out = self.base / 'packages'
        self.repo.mkdir()
        self.out.mkdir()
        self.write(self.out / f'Alexish-Archive-{VERSION}-setup.exe',
                   b'MZ synthetic placeholder; this is not a real installer')
        self.make_repository()

    def tearDown(self):
        self.temporary.cleanup()

    def write(self, path, content):
        path.parent.mkdir(parents=True, exist_ok=True)
        if isinstance(content, str):
            content = content.encode('utf-8')
        path.write_bytes(content)

    def git(self, *arguments, check=True):
        environment = dict(os.environ)
        environment.update({'GIT_CONFIG_NOSYSTEM': '1', 'GIT_CONFIG_GLOBAL': os.devnull,
                            'GIT_TERMINAL_PROMPT': '0'})
        result = subprocess.run(
            ['git', '-C', str(self.repo), '-c', 'core.autocrlf=false', '-c', 'commit.gpgsign=false',
             '-c', 'user.name=Release Package Test', '-c', 'user.email=release-package@example.invalid',
             *arguments],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=environment, check=False)
        if check and result.returncode != 0:
            self.fail(f'git {arguments} failed: {result.stderr.decode("utf-8", "replace")}')
        return result.stdout

    def make_repository(self):
        (self.repo / 'scripts').mkdir(parents=True, exist_ok=True)
        shutil.copy2(PACKAGE_SCRIPT, self.repo / 'scripts' / 'package.py')
        for path in PACKAGE.REQUIRED_PATHS:
            target = self.repo / path
            if not target.exists():
                self.write(target, f'Synthetic release-package fixture for {path}\n')
        for path in PACKAGE.EXCLUDED_TRACKED:
            self.write(self.repo / path, f'Synthetic internal material that must stay private: {path}\n')
        self.write(self.repo / 'README.md',
                   '# Synthetic archive\n\n[Public architecture](docs/ARCHITECTURE.md)\n')
        self.write(self.repo / 'src/Archive/Archive.csproj',
                   f'<Project><PropertyGroup><Version>{VERSION}</Version></PropertyGroup></Project>\n')
        for path in EXTRA_TRACKED:
            self.write(self.repo / path, f'Synthetic tracked extra for {path}\n')
        self.git('init', '-q', '-b', 'main')
        self.git('add', '-A')
        self.git('commit', '-q', '-m', 'Synthetic release snapshot')

    def run_package(self, output=None, *extra):
        environment = dict(os.environ)
        environment.update({'PYTHONIOENCODING': 'utf-8', 'PYTHONUTF8': '1'})
        return subprocess.run(
            [sys.executable, '-I', str(self.repo / 'scripts' / 'package.py'),
             '--output', str(output or self.out), *extra],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding='utf-8', errors='replace',
            cwd=str(self.base), env=environment, check=False)

    def remove_internal_files(self):
        """Turn the fixture into a clean public export: none of the 35 internal paths."""
        for path in PACKAGE.EXCLUDED_TRACKED:
            self.git('rm', '-q', path)
        self.git('commit', '-q', '-m', 'Publish only the clean public tree')

    def snapshot_paths(self):
        raw = self.git('ls-tree', '-r', '-z', '--full-tree', 'HEAD')
        paths = []
        for record in raw.split(b'\0'):
            if record:
                paths.append(record.partition(b'\t')[2].decode('utf-8'))
        return sorted(paths)

    def expected_members(self, paths=None):
        if paths is None:
            paths = [path for path in self.snapshot_paths() if path not in PACKAGE.EXCLUDED_TRACKED]
        return sorted(f'alexish-archive/{path}' for path in paths)

    def assert_no_package_outputs(self):
        names = sorted(path.name for path in self.out.iterdir())
        self.assertEqual(names, [f'Alexish-Archive-{VERSION}-setup.exe'],
                         'A failed packaging run must not leave release artifacts')

    def commit_all(self, message):
        self.git('add', '-A')
        self.git('commit', '-q', '-m', message)

    def test_full_snapshot_on_temporary_output(self):
        result = self.run_package()
        self.assertEqual(result.returncode, 0, result.stderr)
        report = json.loads(result.stdout)
        commit = self.git('rev-parse', 'HEAD').decode('ascii').strip()
        paths = self.snapshot_paths()
        excluded = set(PACKAGE.EXCLUDED_TRACKED)
        published = [path for path in paths if path not in excluded]
        extension_paths = sorted(path for path in paths if path.startswith('extension/'))

        source_zip = self.out / f'Alexish-Archive-{VERSION}-source.zip'
        extension_zip = self.out / f'Alexish-Archive-{VERSION}-browser-extension.zip'
        with zipfile.ZipFile(source_zip) as archive:
            self.assertIsNone(archive.testzip())
            self.assertEqual(sorted(archive.namelist()), self.expected_members(published))
            self.assertEqual(len(archive.namelist()), len(set(archive.namelist())))
            for path in published:
                self.assertEqual(archive.read(f'alexish-archive/{path}'), (self.repo / path).read_bytes(), path)
            for path in ('AGENTS.md', 'docs/ACCEPTANCE-FIXES-0.7.0.md',
                         'docs/OWNER-REQUIREMENTS-MATRIX.md', 'docs/WORKSPACE-IMPLEMENTATION.md',
                         'docs/screenshots/0.8.0/01-general.png'):
                self.assertIn(path, excluded)
                self.assertNotIn(f'alexish-archive/{path}', archive.namelist())
            for required in ('integrations/deepseek-harness/index.js',
                             'integrations/deepseek-harness/vendor/cosmokit/LICENSE',
                             'integrations/deepseek-harness/vendor/schemastery/LICENSE',
                             'licenses/Npgsql-LICENSE.txt', 'licenses/extra-LICENSE.txt',
                             'tests/extension.test.mjs', 'tests/extra-checks.cjs',
                             'docs/ARCHITECTURE.md', 'scripts/build.ps1', 'scripts/package.py'):
                self.assertIn(f'alexish-archive/{required}', archive.namelist())
            self.assertFalse(any('/.git/' in name for name in archive.namelist()))

        with zipfile.ZipFile(extension_zip) as archive:
            self.assertIsNone(archive.testzip())
            self.assertEqual(sorted(archive.namelist()), extension_paths)
            self.assertIn('extension/collection-policy.mjs', archive.namelist())

        unpacked = self.out / f'Alexish-Archive-{VERSION}-browser-extension'
        self.assertEqual((unpacked / 'extension' / 'collection-policy.mjs').read_bytes(),
                         (self.repo / 'extension/collection-policy.mjs').read_bytes())

        self.assertEqual(report['version'], VERSION)
        self.assertEqual(report['sourceCommit'], commit)
        self.assertEqual(report['sourceFiles'], len(published))
        self.assertEqual(report['extensionFiles'], len(extension_paths))
        self.assertEqual(report['excludedFiles'],
                         [{'path': path, 'reason': PACKAGE.EXCLUDED_TRACKED[path]} for path in sorted(excluded)])
        self.assertTrue(report['zipBytesVerified'])
        self.assertEqual([entry['file'] for entry in report['packages']],
                         [f'Alexish-Archive-{VERSION}-setup.exe', source_zip.name, extension_zip.name])
        self.assertEqual(json.loads((self.out / 'package-verification.json').read_text(encoding='utf-8')), report)

        checksum_lines = (self.out / 'SHA256.txt').read_text(encoding='utf-8').splitlines()
        self.assertEqual(len(checksum_lines), 3)
        for line, entry in zip(checksum_lines, report['packages']):
            digest, name = line.split('  ', 1)
            self.assertEqual(name, entry['file'])
            self.assertEqual(digest, entry['sha256'])
            self.assertEqual(entry['sha256'], hashlib.sha256((self.out / name).read_bytes()).hexdigest())
            self.assertEqual(entry['size'], (self.out / name).stat().st_size)

    def test_untracked_extra_files_are_not_packaged(self):
        for relative in ('untracked-extra.txt', '.env', 'settings.json',
                         'integrations/deepseek-harness/vendor/untracked.js',
                         'src/Archive/obj/generated.cs', 'docs/untracked-private.md'):
            self.write(self.repo / relative, 'must never enter the source ZIP\n')
        result = self.run_package()
        self.assertEqual(result.returncode, 0, result.stderr)
        with zipfile.ZipFile(self.out / f'Alexish-Archive-{VERSION}-source.zip') as archive:
            self.assertEqual(sorted(archive.namelist()), self.expected_members())

    def test_new_tracked_file_is_included_without_allowlist_update(self):
        self.write(self.repo / 'assets/new-top-level-file.txt', 'new top-level directory\n')
        self.write(self.repo / 'integrations/deepseek-harness/lib/new-module.js', 'new integration module\n')
        self.commit_all('Add new publishable files')
        paths = self.snapshot_paths()
        published = [path for path in paths if path not in PACKAGE.EXCLUDED_TRACKED]
        result = self.run_package()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads(result.stdout)['sourceFiles'], len(published))
        with zipfile.ZipFile(self.out / f'Alexish-Archive-{VERSION}-source.zip') as archive:
            self.assertEqual(sorted(archive.namelist()), self.expected_members(published))
            self.assertEqual(archive.read('alexish-archive/assets/new-top-level-file.txt'),
                             b'new top-level directory\n')
            self.assertEqual(archive.read('alexish-archive/integrations/deepseek-harness/lib/new-module.js'),
                             b'new integration module\n')

    def test_missing_integrations_snapshot_fails(self):
        self.git('rm', '-r', '-q', 'integrations/deepseek-harness')
        self.git('commit', '-q', '-m', 'Drop integrations from snapshot')
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Required release inventory is missing', result.stderr)
        self.assertIn('integrations/deepseek-harness/index.js', result.stderr)
        self.assertIn('integrations/deepseek-harness/vendor/cosmokit/LICENSE', result.stderr)
        self.assert_no_package_outputs()

    def test_missing_required_test_docs_license_build_script_fails(self):
        anchors = ('tests/extension.test.mjs', 'docs/ARCHITECTURE.md',
                   'licenses/Npgsql-LICENSE.txt', 'scripts/build.ps1',
                   'src/Archive/wwwroot/locales/zh-CN.js',
                   'extension/_locales/ar/messages.json',
                   'installer/languages/ko.nsh',
                   'src/Archive/wwwroot/workspace-help-content-pt-br.js',
                   'tests/module-graph.test.mjs')
        for anchor in anchors:
            with self.subTest(anchor=anchor):
                self.tearDown()
                self.setUp()
                self.assertIn(anchor, PACKAGE.REQUIRED_PATHS)
                self.git('rm', '-q', anchor)
                self.git('commit', '-q', '-m', f'Drop {anchor}')
                result = self.run_package()
                self.assertNotEqual(result.returncode, 0)
                self.assertIn('Required release inventory is missing', result.stderr)
                self.assertIn(anchor, result.stderr)
                self.assert_no_package_outputs()

    def test_every_required_anchor_is_enforced(self):
        synthetic = {path: {'mode': '100644', 'oid': '0' * 40}
                     for path in (*PACKAGE.REQUIRED_PATHS, *PACKAGE.EXCLUDED_TRACKED)}
        self.assertNotIn('AGENTS.md', PACKAGE.REQUIRED_PATHS)
        self.assertIn('AGENTS.md', PACKAGE.EXCLUDED_TRACKED)
        self.assertEqual(len(PACKAGE.REQUIRED_PATHS), len(set(PACKAGE.REQUIRED_PATHS)))
        self.assertFalse(set(PACKAGE.REQUIRED_PATHS) & set(PACKAGE.EXCLUDED_TRACKED))
        PACKAGE.select_source_files(synthetic)
        for anchor in PACKAGE.REQUIRED_PATHS:
            with self.subTest(anchor=anchor):
                reduced = {path: value for path, value in synthetic.items() if path != anchor}
                with self.assertRaisesRegex(PACKAGE.PackagingError,
                                            'Required release inventory is missing from the Git snapshot'):
                    PACKAGE.select_source_files(reduced)
        public = {path: value for path, value in synthetic.items() if path not in PACKAGE.EXCLUDED_TRACKED}
        self.assertEqual(len(PACKAGE.select_source_files(public, public_snapshot=True)), len(public))
        for anchor in PACKAGE.REQUIRED_PATHS:
            with self.subTest(public_anchor=anchor):
                reduced = {path: value for path, value in public.items() if path != anchor}
                with self.assertRaisesRegex(PACKAGE.PackagingError,
                                            'Required release inventory is missing from the Git snapshot'):
                    PACKAGE.select_source_files(reduced, public_snapshot=True)

    def test_public_release_names_are_required(self):
        for path in ('README.en.md', 'docs/showcase/chats-ru.png', 'docs/showcase/chats-en.png',
                     'tests/release-1.0.0.test.mjs'):
            self.assertIn(path, PACKAGE.REQUIRED_PATHS)
        self.assertNotIn('tests/release-0.9.1.test.mjs', PACKAGE.REQUIRED_PATHS)
        self.assertNotIn('README.en.md', PACKAGE.EXCLUDED_TRACKED)
        self.assertNotIn('docs/showcase/chats-ru.png', PACKAGE.EXCLUDED_TRACKED)

    def test_public_snapshot_builds_from_clean_export_without_internal_files(self):
        self.remove_internal_files()
        result = self.run_package(None, '--public-snapshot')
        self.assertEqual(result.returncode, 0, result.stderr)
        report = json.loads(result.stdout)
        paths = self.snapshot_paths()
        self.assertEqual(report['sourceMode'], 'public-snapshot')
        self.assertEqual(report['excludedFiles'], [])
        self.assertEqual(report['sourceFiles'], len(paths))
        self.assertFalse(set(paths) & set(PACKAGE.EXCLUDED_TRACKED))
        with zipfile.ZipFile(self.out / f'Alexish-Archive-{VERSION}-source.zip') as archive:
            self.assertEqual(sorted(archive.namelist()), self.expected_members(paths))
            for path in ('README.en.md', 'docs/showcase/chats-ru.png', 'docs/showcase/chats-en.png',
                         'tests/release-1.0.0.test.mjs'):
                self.assertIn(f'alexish-archive/{path}', archive.namelist())
            for path in PACKAGE.EXCLUDED_TRACKED:
                self.assertNotIn(f'alexish-archive/{path}', archive.namelist())

    def test_public_snapshot_flag_rejects_internal_files(self):
        result = self.run_package(None, '--public-snapshot')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('public snapshot must not track excluded internal files', result.stderr)
        self.assert_no_package_outputs()

    def test_default_mode_still_requires_private_tree_and_does_not_fall_back(self):
        self.remove_internal_files()
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('EXCLUDED_TRACKED names files absent', result.stderr)
        self.assertIn('--public-snapshot', result.stderr)
        self.assert_no_package_outputs()

    def test_public_snapshot_still_requires_inventory_and_safe_tree(self):
        self.remove_internal_files()
        self.git('rm', '-q', 'docs/showcase/chats-en.png')
        self.git('commit', '-q', '-m', 'Drop a required public file')
        result = self.run_package(None, '--public-snapshot')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Required release inventory is missing', result.stderr)
        self.assertIn('docs/showcase/chats-en.png', result.stderr)
        self.assert_no_package_outputs()

    def test_public_snapshot_rejects_tracked_private_suffix(self):
        self.remove_internal_files()
        self.write(self.repo / 'docs/leaked-build.zip', 'not allowed in a public export\n')
        self.commit_all('Track a forbidden archive')
        result = self.run_package(None, '--public-snapshot')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Private or generated files are tracked', result.stderr)
        self.assert_no_package_outputs()

    def test_markdown_links_to_excluded_files_are_rejected(self):
        link_cases = (
            ('README.md', 'See [developer rules](AGENTS.md).'),
            ('README.md', 'See [old report](docs/ACCEPTANCE-FIXES-0.7.0.md#details).'),
            ('README.md', '[rules]: AGENTS.md'),
            ('README.md', '<a href="docs/OWNER-REQUIREMENTS-MATRIX.md">matrix</a>'),
            ('docs/ARCHITECTURE.md', 'See [rules](../AGENTS.md) and [web](SETUP.md).'),
        )
        for source, text in link_cases:
            with self.subTest(source=source, text=text):
                with self.assertRaisesRegex(PACKAGE.PackagingError,
                                            'Published Markdown links point to excluded internal files'):
                    PACKAGE.validate_markdown_links({source: text.encode('utf-8')})
        PACKAGE.validate_markdown_links({
            'README.md': ('[public](docs/ARCHITECTURE.md#part) [site](https://example.invalid/rules) '
                          '[section](#start) [license](LICENSE)\n').encode('utf-8'),
            'docs/ARCHITECTURE.md': '[setup](SETUP.md) [rules](../docs/SETUP.md)\n'.encode('utf-8'),
        })

    def test_readme_link_to_excluded_file_fails_without_output(self):
        readme = self.repo / 'README.md'
        readme.write_bytes(readme.read_bytes() + b'\n[Internal report](docs/ACCEPTANCE-FIXES-0.7.0.md)\n')
        self.commit_all('Link an excluded internal report from README')
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Published Markdown links point to excluded internal files', result.stderr)
        self.assertIn('README.md', result.stderr)
        self.assert_no_package_outputs()

    def test_missing_working_tree_file_fails_without_output(self):
        missing = 'tests/extra-checks.cjs'
        (self.repo / missing).unlink()
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('missing from the working tree', result.stderr)
        self.assertIn(missing, result.stderr)
        self.assert_no_package_outputs()

    def test_modified_working_tree_file_fails_without_output(self):
        modified = 'tests/extra-checks.cjs'
        with (self.repo / modified).open('ab') as handle:
            handle.write(b'local uncommitted change\n')
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Working tree differs from the Git snapshot', result.stderr)
        self.assertIn(modified, result.stderr)
        self.assert_no_package_outputs()

    def test_unsafe_tracked_files_fail(self):
        for relative in ('integrations/deepseek-harness/vendor/debug.log', '.env',
                         'src/Archive/obj/generated.cs', 'docs/build-output.zip'):
            self.write(self.repo / relative, 'unsafe tracked content\n')
        self.commit_all('Track generated and private files')
        result = self.run_package()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Private or generated files are tracked', result.stderr)
        for relative in ('debug.log', '.env', 'src/Archive/obj/generated.cs', 'docs/build-output.zip'):
            self.assertIn(relative, result.stderr)
        self.assert_no_package_outputs()

    def test_explicit_exclusion_needs_reason_and_is_reported(self):
        excluded = 'docs/EXTRA-GUIDE.md'
        original = PACKAGE.EXCLUDED_TRACKED
        try:
            PACKAGE.EXCLUDED_TRACKED = {excluded: 'Reviewed internal note'}
            out = self.base / 'excluded-output'
            out.mkdir()
            self.write(out / f'Alexish-Archive-{VERSION}-setup.exe', b'placeholder')
            report = PACKAGE.package(self.repo, out)
            self.assertEqual(report['excludedFiles'], [{'path': excluded, 'reason': 'Reviewed internal note'}])
            self.assertEqual(report['sourceFiles'], len(self.snapshot_paths()) - 1)
            with zipfile.ZipFile(out / f'Alexish-Archive-{VERSION}-source.zip') as archive:
                self.assertNotIn(f'alexish-archive/{excluded}', archive.namelist())
                self.assertEqual(sorted(archive.namelist()),
                                 self.expected_members([path for path in self.snapshot_paths() if path != excluded]))

            PACKAGE.EXCLUDED_TRACKED = {excluded: '   '}
            bad = self.base / 'no-reason-output'
            bad.mkdir()
            self.write(bad / f'Alexish-Archive-{VERSION}-setup.exe', b'placeholder')
            with self.assertRaisesRegex(PACKAGE.PackagingError, 'written reason'):
                PACKAGE.package(self.repo, bad)
            self.assertEqual([path.name for path in bad.iterdir()], [f'Alexish-Archive-{VERSION}-setup.exe'])
        finally:
            PACKAGE.EXCLUDED_TRACKED = original

    def test_installer_payload_with_excluded_material_is_rejected(self):
        out = self.base / 'payload-output'
        out.mkdir()
        self.write(out / f'Alexish-Archive-{VERSION}-setup.exe', b'placeholder')
        self.write(out / 'payload/README.md', b'public readme\n')
        self.write(out / 'payload/docs/SETUP.md', b'public setup\n')
        self.write(out / 'payload/docs/ACCEPTANCE-FIXES-0.7.0.md', b'internal report\n')
        self.write(out / 'payload/docs/screenshots/0.8.0/01-general.png', b'internal image\n')
        with self.assertRaisesRegex(PACKAGE.PackagingError,
                                    'Installer payload contains excluded internal files'):
            PACKAGE.package(self.repo, out)
        self.assertEqual([path.name for path in out.iterdir()],
                         [f'Alexish-Archive-{VERSION}-setup.exe', 'payload'])
        for relative in ('docs/ACCEPTANCE-FIXES-0.7.0.md', 'docs/screenshots/0.8.0/01-general.png'):
            (out / 'payload' / relative).unlink()
        report = PACKAGE.package(self.repo, out)
        self.assertEqual(report['version'], VERSION)
        self.assertTrue((out / f'Alexish-Archive-{VERSION}-source.zip').exists())

    def test_archive_verification_rejects_missing_extra_and_changed_members(self):
        with tempfile.TemporaryDirectory(prefix='alexish-release-package-zip-') as directory:
            archive_path = Path(directory) / 'fixture.zip'
            with zipfile.ZipFile(archive_path, 'w') as archive:
                archive.writestr('alexish-archive/a.txt', b'a')
                archive.writestr('alexish-archive/b.txt', b'b')
            PACKAGE.verify_archive(archive_path, {'alexish-archive/a.txt': b'a',
                                                  'alexish-archive/b.txt': b'b'})
            with self.assertRaisesRegex(PACKAGE.PackagingError, 'extra='):
                PACKAGE.verify_archive(archive_path, {'alexish-archive/a.txt': b'a'})
            with self.assertRaisesRegex(PACKAGE.PackagingError, 'missing='):
                PACKAGE.verify_archive(archive_path, {'alexish-archive/a.txt': b'a',
                                                      'alexish-archive/b.txt': b'b',
                                                      'alexish-archive/c.txt': b'c'})
            with self.assertRaisesRegex(PACKAGE.PackagingError, 'bytes differ'):
                PACKAGE.verify_archive(archive_path, {'alexish-archive/a.txt': b'a',
                                                      'alexish-archive/b.txt': b'changed'})


if __name__ == '__main__':
    unittest.main(verbosity=2)
