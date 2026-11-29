import re
import unittest
from pathlib import Path


class CustodianCleanupLifecycleTests(unittest.TestCase):
    def test_existing_save_arms_cleanup_only_after_ownership_restore(self):
        root = Path(__file__).resolve().parents[1] / "CityBikes"
        source = (root / "CityBikesPersistence.cs").read_text(encoding="utf-8-sig")

        def method(signature):
            start = source.index(signature)
            end = source.index("\n    }", start)
            return source[start:end]

        deserialize = method("public void Deserialize<TReader>")
        self.assertLess(deserialize.index("_loadedForCleanup = false;"),
                        deserialize.index("DeserializeDistribution(reader, schema);"))
        self.assertIn("_restoreOwnership = true;", deserialize)
        restore = method("private void RestoreSavedOwnership()")
        self.assertRegex(restore, r"_restoreOwnership = false;\s*_loadedForCleanup = true;")
        self.assertLess(restore.index("foreach (var lease"), restore.index("_loadedForCleanup = true;"))
        self.assertNotIn("_loadedForCleanup = true;", re.search(
            r"public void PostDeserialize\(Context context\).*?}", source, re.S).group())
