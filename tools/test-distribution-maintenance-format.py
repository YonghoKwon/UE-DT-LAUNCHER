from ci_text import configure_console
configure_console()

from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest


spec = spec_from_file_location('distribution_maintenance', Path(__file__).with_name('test-distribution-maintenance.py'))
maintenance = module_from_spec(spec)
spec.loader.exec_module(maintenance)


class StorageFormatTests(unittest.TestCase):
    nonce = 'db' + '0' * 30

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
