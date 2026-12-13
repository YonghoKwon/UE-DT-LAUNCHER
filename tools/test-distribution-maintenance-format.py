from ci_text import configure_console
configure_console()

from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
import stat
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import MagicMock, Mock, patch


spec = spec_from_file_location('distribution_maintenance', Path(__file__).with_name('test-distribution-maintenance.py'))
maintenance = module_from_spec(spec)
spec.loader.exec_module(maintenance)


class StorageFormatTests(unittest.TestCase):
    nonce = 'db' + '0' * 30

    def test_progress_claim_with_db_prefix_is_json(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            progress = root / 'authority' / 'progress'
            progress.mkdir(parents=True)
            (progress / f'fixture.{self.nonce}.json').write_text('{}', encoding='ascii')
            maintenance.verify_storage_format(root)

    def test_progress_does_not_hide_databases(self):
        for name in ('fixture.db', 'fixture.db-wal', f'fixture.db.{self.nonce}.json',
                     'fixture.db123.json'):
            with self.subTest(name=name), TemporaryDirectory() as directory:
                root = Path(directory)
                progress = root / 'authority' / 'progress'
                progress.mkdir(parents=True)
                (progress / name).touch()
                with self.assertRaisesRegex(RuntimeError, 'unexpected storage format'):
                    maintenance.verify_storage_format(root)

    def test_disappearing_atomic_file_still_fails_without_exposing_its_path(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            status = root / 'upload-status'
            status.mkdir()
            candidate = status / f'.1.0.0.json.{self.nonce}.tmp'
            candidate.touch()
            original_lstat = Path.lstat

            def remove_then_stat(path):
                if path == candidate:
                    candidate.unlink()
                return original_lstat(path)

            with patch.object(Path, 'lstat', remove_then_stat), self.assertRaisesRegex(
                    RuntimeError, r'^Maintenance storage format inspection failed: status/missing$'):
                maintenance.verify_storage_format(root)

    def test_enumeration_permission_error_is_reported_without_its_path(self):
        with TemporaryDirectory() as directory:
            with patch.object(maintenance.os, 'scandir', side_effect=PermissionError(13, 'fixture denied', directory)):
                with self.assertRaisesRegex(RuntimeError, r'^Maintenance storage format inspection failed: enumeration/denied$'):
                    maintenance.verify_storage_format(Path(directory))

    def test_child_with_database_cannot_be_skipped_when_status_access_is_denied(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            child = root / 'authority'
            child.mkdir()
            (child / 'bad.db').touch()
            with self.assertRaisesRegex(RuntimeError, 'unexpected storage format'):
                maintenance.verify_storage_format(root)

            original_lstat = Path.lstat

            def deny_child_status(path):
                if path == child:
                    raise PermissionError(13, 'private child denied', str(path))
                return original_lstat(path)

            with patch.object(Path, 'lstat', deny_child_status), self.assertRaisesRegex(
                    RuntimeError, r'^Maintenance storage format inspection failed: status/denied$'):
                maintenance.verify_storage_format(root)

    def test_child_is_dir_error_does_not_hide_database(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            child = root / 'authority'
            child.mkdir()
            (child / 'bad.db').touch()
            original_scandir = maintenance.os.scandir

            def deny_entry_is_dir(path):
                if Path(path) != root:
                    return original_scandir(path)
                entry = Mock(path=str(child))
                entry.name = child.name
                entry.is_dir.side_effect = PermissionError(13, 'private child denied', str(child))
                scan = MagicMock()
                scan.__enter__.return_value = scan
                scan.__iter__.return_value = [entry]
                scan.__next__.side_effect = [entry]
                return scan

            with patch.object(maintenance.os, 'scandir', deny_entry_is_dir), self.assertRaisesRegex(
                    RuntimeError, r'^Maintenance used an unexpected storage format: authority/file/other$'):
                maintenance.verify_storage_format(root)

    def test_reparse_points_report_the_link_type_without_traversing(self):
        cases = (
            ('symbolic-link', SimpleNamespace(st_mode=stat.S_IFLNK)),
            ('junction', SimpleNamespace(st_mode=stat.S_IFDIR, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT,
                                         st_reparse_tag=maintenance.JUNCTION_TAG)),
            ('other-reparse-point', SimpleNamespace(st_mode=stat.S_IFDIR, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)),
        )
        for kind, status in cases:
            for linked_root in (False, True):
                with self.subTest(kind=kind, linked_root=linked_root), TemporaryDirectory() as directory:
                    root = Path(directory)
                    link = root if linked_root else root / 'linked'
                    if not linked_root:
                        link.mkdir()
                    (link / 'outside.db').touch()
                    original_lstat = Path.lstat

                    def classify_link(path):
                        return status if path == link else original_lstat(path)

                    with patch.object(Path, 'lstat', classify_link), patch.object(
                            maintenance.os, 'scandir', wraps=maintenance.os.scandir) as scan:
                        with self.assertRaisesRegex(RuntimeError, rf'^Maintenance storage format inspection failed: status/{kind}$'):
                            maintenance.verify_storage_format(root)
                        if linked_root:
                            scan.assert_not_called()
                        else:
                            scan.assert_called_once_with(root)

    def test_upload_status_atomic_residue_is_not_a_database(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            status = root / 'upload-status'
            status.mkdir()
            (status / f'.1.0.0.json.{self.nonce}.tmp').touch()
            maintenance.verify_storage_format(root)

    def test_database_artifacts_remain_rejected_alongside_valid_residue(self):
        for artifact in ('distribution.db', 'distribution.db-wal', 'distribution.db-shm',
                         'distribution.db-journal', 'distribution.pre-v6-20261202.db'):
            with self.subTest(artifact=artifact), TemporaryDirectory() as directory:
                root = Path(directory)
                status = root / 'upload-status'
                status.mkdir()
                (status / f'.1.0.0.json.{self.nonce}.tmp').touch()
                (status / artifact).touch()
                with self.assertRaisesRegex(RuntimeError, 'unexpected storage format'):
                    maintenance.verify_storage_format(root)

    def test_non_product_shapes_do_not_bypass_the_check(self):
        for parent, name, is_directory in (
                ('processing', f'.1.0.0.json.{self.nonce}.tmp', False),
                ('upload-status', f'.1.0.0.json.{self.nonce}.tmp', True),
                ('upload-status', f'.distribution.db.json.{self.nonce}.tmp', False),
                ('upload-status', f'.1.0.0.{self.nonce}.tmp', False),
                ('upload-status', '.1.0.0.json.db00.tmp', False)):
            with self.subTest(parent=parent, name=name, is_directory=is_directory), TemporaryDirectory() as directory:
                root = Path(directory)
                location = root / parent
                location.mkdir()
                candidate = location / name
                if is_directory:
                    candidate.mkdir()
                else:
                    candidate.touch()
                with self.assertRaisesRegex(RuntimeError, 'unexpected storage format'):
                    maintenance.verify_storage_format(root)


if __name__ == '__main__':
    unittest.main()
