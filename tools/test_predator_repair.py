"""Execute narrow manual repair policy offline; never access the game process."""
import unittest
from pathlib import Path
from test_ha4_install import functions
from test_shield_policy import Script


class PredatorRepairTests(unittest.TestCase):
    def setUp(self):
        source = Path(__file__).resolve().parents[1] / 'mod/seai_restore_predator.cs'
        self.script = Script(functions(source.read_bytes())['SEAIPredatorRepair::apply'])
        self.vehicles = {41: 0, 33: 2}
        self.pilots = {11: True, 2: True}
        self.receipt = ''
        self.checks = []
        self.script.native.update(
            isFile=lambda name: bool(self.receipt),
            echo=lambda *args: None,
            getDate=lambda n: 'fixture',
            fileWrite=self.receipt_write,
            InventoryVehicleAdjust=self.vehicle_adjust,
            InventoryPilotSet=lambda planet, pilot, available: self.pilots.__setitem__(pilot, available),
            inventoryList=lambda *args: self.checks.append(args))

    def receipt_write(self, *args):
        self.receipt = 'seai-predator-repair-used.txt'

    def vehicle_adjust(self, planet, vehicle, amount):
        self.assertEqual(planet, -1)
        self.vehicles[vehicle] = self.vehicles.get(vehicle, 0) + amount

    def test_confirmed_missing_reward_restored_without_touching_other_inventory(self):
        self.script.call('SEAIPredatorRepair::apply', 'HA5')
        self.assertEqual(self.vehicles, {41: 1, 33: 2})
        self.assertEqual(self.pilots, {11: True, 2: True, 10: True, 12: True, 3: True, 14: True, 13: True})
        self.assertEqual(self.checks, [(-1, 41), ('mars', 10)])

    def test_other_missions_refused(self):
        for mission in ('ha4', 'ha6', '', 'ca5'):
            self.script.call('SEAIPredatorRepair::apply', mission)
        self.assertEqual(self.vehicles[41], 0)
        self.assertEqual(self.receipt, '')

    def test_repeated_execution_does_not_duplicate_predator(self):
        for _ in range(3):
            self.script.call('SEAIPredatorRepair::apply', 'ha5')
        self.assertEqual(self.vehicles[41], 1)

    def test_receipt_blocks_repeat_after_restart(self):
        self.receipt = 'seai-predator-repair-used.txt'
        self.script.call('SEAIPredatorRepair::apply', 'ha5')
        self.assertEqual(self.vehicles[41], 0)
        self.assertEqual(self.checks, [])


if __name__ == '__main__':
    unittest.main()
