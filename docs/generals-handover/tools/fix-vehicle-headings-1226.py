"""fix-vehicle-headings-1226.py. Vehicles point where they drive: the USA and China construction vehicles, the Radar Van, the Chinook (body, rotors,
ground shadow) and the Battleship, drawn at even screen angles (at 45 degrees they showed 51.9, up to 18.9 degrees off), their sequences saying so.

    GENERALS_ARCH=<tree> py -I -B tools/fix-vehicle-headings-1226.py --check | --apply | --verify | --revert

One request with tools/wire-screen-true-parts-1226.py, which puts the turrets, the dish and the fire ports where these pictures have them: neither
goes up alone. The sheet swap and added pack files of tools/fix-soldiers-1226.py with roster/_work/art-1221/vehicle-headings-row
(tools/scratch/vehicle-headings-build-1226.py). Live writes need VEHICLEHEADINGS1226_LIVE_HOLD."""
import importlib.util
import pathlib

P = pathlib.Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("soldiers", P / "tools/fix-soldiers-1226.py")
row = importlib.util.module_from_spec(spec)
spec.loader.exec_module(row)
row.WORK = P / "roster/_work/art-1221/vehicle-headings-row"
row.HOLD = "VEHICLEHEADINGS1226_LIVE_HOLD"
row.NAMES = {"Rules": "rules_vehicle_headings_1226.yaml", "Sequences": "sequences_vehicle_headings_1226.yaml"}

if __name__ == "__main__":
    row.main()
