import pathlib
import subprocess
import sys
import tempfile
import unittest


PRUNER = pathlib.Path(__file__).resolve().parents[1] / 'deploy' / 'prune-releases.py'


class DeployRetentionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.base = pathlib.Path(self.temp.name).resolve()
        self.releases = self.base / 'releases'
        self.releases.mkdir()
        self.active = self.release('1.0.116-20261203030000')
        self.previous = self.release('1.0.115-20261201040926')
        self.old = self.release('1.0.114-20261130151707')

    def release(self, name):
        target = self.releases / name
        target.mkdir()
        (target / 'jarvis-mcp-server').touch()
        (target / 'jarvis-mcp-server.runtimeconfig.json').touch()
        return target

    def prune(self, *flags, previous=None):
        return subprocess.run(
            [sys.executable, str(PRUNER), str(self.releases), str(self.active),
             str(self.previous if previous is None else previous), *flags],
            check=False, capture_output=True, text=True,
        )

    def test_prunes_only_managed_releases_and_keeps_exact_previous(self):
        # Directory ordering cannot override the actual previous working release.
        failed = self.release('1.0.117-20261203040000')
        other = self.releases / 'operator-files'
        other.mkdir()
        backup = self.base / 'backups'
        backup.mkdir()
        result = self.prune()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(set(self.releases.iterdir()), {self.active, self.previous, other})
        self.assertFalse(failed.exists())
        self.assertTrue(backup.is_dir())

    def test_dry_run_leaves_old_release_in_place(self):
        result = self.prune('--dry-run')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(self.old.name, result.stdout)
        self.assertTrue(self.old.is_dir())

    def test_missing_rollback_refuses_to_delete_anything(self):
        self.previous.rename(self.base / 'rollback-outside')
        result = self.prune()
        self.assertNotEqual(result.returncode, 0)
        self.assertTrue(self.old.is_dir())

    @unittest.skipUnless(sys.platform.startswith('linux'), 'Linux deploy host')
    def test_does_not_follow_symlinks_or_remove_process_cwd(self):
        outside = self.base / 'persistent-data'
        outside.mkdir()
        (outside / 'keep').touch()
        (self.releases / '1.0.113-20261129000000').symlink_to(outside, target_is_directory=True)
        with subprocess.Popen(['sleep', '30'], cwd=self.old) as using_release:
            try:
                result = self.prune()
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertTrue(self.old.is_dir())
                self.assertTrue((outside / 'keep').is_file())
                self.assertTrue((self.releases / '1.0.113-20261129000000').is_symlink())
            finally:
                using_release.terminate()


if __name__ == '__main__':
    unittest.main()
