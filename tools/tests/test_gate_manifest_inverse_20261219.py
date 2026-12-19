"""Inverse patch identity and the declared-overlap guard, in temporary repos."""
import unittest
import test_gate_manifest_check_01 as base

gm = base.gm


class GateManifestInverseTest(unittest.TestCase):
    setUp = base.GateManifestCheckTest.setUp
    tearDown = base.GateManifestCheckTest.tearDown
    commit = base.GateManifestCheckTest.commit
    manifest_file = base.GateManifestCheckTest.manifest_file
    run_main = base.GateManifestCheckTest.run_main
    revert_fixture = base.GateManifestCheckTest.revert_fixture

    def assert_revert_refused(self, fix, revert):
        self.assertEqual(gm.reverse_patch_id(str(self.repo), fix), gm.patch_id(str(self.repo), revert))
        inv = base.inventory_table([(fix, 'FIX', 'on record'), (revert, 'REVERT', 'on record')])
        inv += f'overlap: {fix} by {revert}\n'
        code, out = self.run_main(f'FIX {fix}\noverlaps: {revert}\nREVERT {revert}\n', 'main', inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn('is a revert of', out)

    def test_nonroot_inverse_matches_and_is_refused(self):
        fix, revert = self.revert_fixture()
        self.assert_revert_refused(fix, revert)

    def test_root_inverse_matches_and_is_refused(self):
        root = self.commit('root.txt', 'root\n', 'root addition')
        base.git(self.repo, 'rm', '-q', 'root.txt')
        base.git(self.repo, *base.IDENT, 'commit', '-q', '-m', 'remove root')
        self.assert_revert_refused(root, base.git(self.repo, 'rev-parse', 'HEAD'))

    def test_reviewed_nonrevert_overlap_still_passes_chain(self):
        self.commit('f.txt', 'one\n', 'base')
        fix = self.commit('f.txt', 'one\nfix\n', 'fix')
        overlap = self.commit('f.txt', 'one\nfix\nextra\n', 'legitimate overlap')
        inv = base.inventory_table([(fix, 'FIX', 'on record'), (overlap, 'OVERLAP', 'on record')])
        inv += f'overlap: {fix} by {overlap}\n'
        code, out = self.run_main(f'FIX {fix}\noverlaps: {overlap}\nOVERLAP {overlap}\n', 'main', inventory=inv)
        self.assertEqual(code, 0, out)
        self.assertIn('survival via overlap chain', out)