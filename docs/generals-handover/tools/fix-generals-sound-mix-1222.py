#!/usr/bin/env python3
"""fix-generals-sound-mix-1222.py. Generals only: bytes of 124 clips in bits/generals.

    GENERALS_ARCH=<tree> py -I -B tools/fix-generals-sound-mix-1222.py --check | --apply | --verify | --revert

Retail plays every sound at its event's Volume (SoundEffects.ini, Voice.ini, Speech.ini). The number goes to Miles (MilesAudioManager.cpp: event volume x slider into
AIL_set_sample_volume_pan), and Miles 6.5a and later take it as linear in LOUDNESS, not amplitude: half is 10 dB down (RAD's development history, radgametools.com/
msshist.htm, 6.5a, 2002-05-30; the game ships mss32.dll 6.5c). The same scale for the positional (3D) samples is an assumption. Our clips are retail's own samples and
a weapon's, effect's or voice's clip plays at full here, so a sound retail turns down (money deposit 30 percent, building select lines 40 to 45) is far louder than in
the original. This scales each such clip to its retail Volume measured against the unit voices (median 90): gain dB = 33.2 x log10(Volume/90), only clips 3 dB or
more too loud (124), each as 16 bit PCM WAVE under the same name (the engine reads the header, not the extension). Our engine has one slider per channel (effects,
announcer, unit voices) and no other attenuation, so nothing is lowered twice; clips the pack's yaml already turns down (Volume on an ambient or turret loop), clips
upstream's rules also name, radio copies and their sources, and clips other pending sound tools write are not touched. Audit: roster/_work/sound-1221/loud/.
The untouched originals are kept in roster/data/sound-mix-originals-1222 (never removed by this tool) and every scaling starts from them, never from this tool's own
output. Every clip is written beside itself and renamed in. --revert puts them back and compares all 124 with their originals; if any clip is neither the original nor
this tool's output, apply and revert fail and write nothing. --apply and --revert name their tree in GENERALS_ARCH; live also needs SOUNDMIX1222_LIVE_HOLD."""
import argparse
import hashlib
import importlib.util
import os
import pathlib
import struct
import sys

sys.dont_write_bytecode = True
PROJ = pathlib.Path(__file__).resolve().parent.parent
LIVE = PROJ.parents[2] / "Game Sources and Development Reference Materials" / "Cameo-mod (archive)"
ORIGINALS = PROJ / "roster" / "data" / "sound-mix-originals-1222"  # the untouched clips, kept for good
BITS = "mods/cameo/bits/generals"

# (clip, dB taken off, sha256 before (20), sha256 after (20))  # retail event and its Volume
TABLE = (
    ("ucredupa.wav", 15.8, "aafb9ebfdbcb5d00f415", "80bcf4135e4aa9544c67"),  # MoneyDeposited 30.0%
    ("gexpmolc.wav", 13.6, "73230a3246e1f45d2f89", "391c55b91ecac2464a59"),  # MolotovCocktailShatter 35.0%
    ("gexpmolf.wav", 13.6, "ae901b5f85461160f6eb", "40d4fbb14d2be0212522"),  # MolotovCocktailShatter 35.0%
    ("gexpmole.wav", 13.6, "be38283363237ee03d97", "107f6f18c0c46d6b2ab3"),  # MolotovCocktailShatter 35.0%
    ("gexpmold.wav", 13.6, "3c633dd75ca41b818993", "3c6231a0744d044ad400"),  # MolotovCocktailShatter 35.0%
    ("gexpmolb.wav", 13.6, "c819de68968a6f31572c", "89f0e99ed6b33fbe4792"),  # MolotovCocktailShatter 35.0%
    ("gexpmola.wav", 13.6, "2111c29b20ffdc6fb6b1", "a769725933caae09286b"),  # MolotovCocktailShatter 35.0%
    ("gjetskia.aud", 11.7, "dfde2a26d39360d4db78", "69fda5e0137a5e8a659a"),  # JetSkid 40.0%
    ("gjetskib.aud", 11.7, "9b62a469489e7a42f74d", "357e0a0f44087c26b155"),  # JetSkid 40.0%
    ("vbusstab.aud", 10.0, "5b341362f6d1708b58fa", "9ca9454842570416077b"),  # BattleBusMoveStart 45.0%
    ("gradarup.aud", 10.0, "ae0a6fae68e3be143435", "f69f84ccad49f3e07741"),  # RadarOn 45.0%
    ("gradardn.aud", 10.0, "ae128e0af46d62a7b249", "b58fff71d8335230ab1f"),  # RadarOff 45.0%
    ("vbusstac.aud", 10.0, "e466f3ae6fd88dff16c6", "c2cb9d5924225632a2eb"),  # BattleBusMoveStart 45.0%
    ("vbusstaa.aud", 10.0, "a018bda99304325b9bf3", "e3ecee4521bbe7974aa9"),  # BattleBusMoveStart 45.0%
    ("vbusstad.aud", 10.0, "a140a7c4e7265f93e2c3", "1a4102f8c940f5c196c5"),  # BattleBusMoveStart 45.0%
    ("vmicstad.aud", 10.0, "e5abd51b0c2cd56d5fac", "b81b5a71b47e5aa4ac65"),  # MicrowaveTankMoveStart 45.0%
    ("vmicstab.aud", 10.0, "06299d1ff41d6b178341", "86c4d9f357ce9e7909b7"),  # MicrowaveTankMoveStart 45.0%
    ("vmicstaa.aud", 10.0, "af3b6137c07d2710b5bf", "8e152f2b66ebe1c01dae"),  # MicrowaveTankMoveStart 45.0%
    ("vmicstac.aud", 10.0, "630fbeb6307f036bfdf7", "2ee2f6a4cf07522b2459"),  # MicrowaveTankMoveStart 45.0%
    ("vbusstae.aud", 10.0, "e300dfb0d6ef99734b6b", "3a54cf9781363dab12d3"),  # BattleBusMoveStart 45.0%
    ("vdralo2c.wav", 8.5, "04f10a3146edf672eeeb", "442b31cbf3702addc4f1"),  # DragonTankWeaponLoop 50.0%
    ("vdralo2a.wav", 8.5, "b0d46069c5da555e75fc", "734306753bdea9286a8a"),  # DragonTankWeaponLoop 50.0%
    ("vdralo2d.wav", 8.5, "5cb99094ae5155433d56", "39c980d9bc07a48560f1"),  # DragonTankWeaponLoop 50.0%
    ("bpatsela.wav", 8.5, "81b18c78c17af8f8a8e5", "aed3034cf4f79ac406f5"),  # PatriotBatterySelect 50.0%
    ("bundsela.wav", 8.5, "a4806bf33d205bf181c8", "917bfc0a90404d310ce8"),  # UndergroundGeneratorSelect 50.0%
    ("vrocstab.aud", 8.5, "ffa4d4850dc270ffcd15", "e6392c10a5176e2757b5"),  # RocketBuggyMoveStart 50.0%
    ("vrocstaa.aud", 8.5, "380c0336f4acd4665691", "bce94ba8493326a659f4"),  # RocketBuggyMoveStart 50.0%
    ("bsuasela.wav", 8.5, "e84a037a3a19132a3fea", "f2f40ae80cfabcd6b67b"),  # SupplyCenterUSASelect 50.0%
    ("vrocstac.aud", 8.5, "8d1931b988c935188866", "5f0e11928ef4bf756825"),  # RocketBuggyMoveStart 50.0%
    ("bbagsela.wav", 8.5, "f414037a1425388adff7", "869417cf627313f01bc4"),  # BarracksGLASelect 50.0%
    ("vcarstac.aud", 7.1, "96ea50b23e31159e1243", "f7340652078362476123"),  # CarMoveStart 55.0%
    ("vcarstab.aud", 7.1, "f0ed600c1a955dc0dffa", "18daaf54110f7419d684"),  # CarMoveStart 55.0%
    ("vgatstac.aud", 7.1, "1690adea4932f1f601d7", "c024f394962c96f0f50a"),  # GattlingTankMoveStart 55.0%
    ("vcarstaa.aud", 7.1, "12587ebdf5bbdf8de294", "10aaf9f9876e0790f091"),  # CarMoveStart 55.0%
    ("vradstac.aud", 7.1, "8292082b115b9e39f08e", "23dd3c7360be2f485d3b"),  # RadarVanMoveStart 55.0%
    ("vgatstaa.aud", 7.1, "37d427ac14d66216528e", "ca5ee645370c0a24390d"),  # GattlingTankMoveStart 55.0%
    ("vradstab.aud", 7.1, "281f4614af1eb0c8f750", "be40e4bd66c545cdb9b0"),  # RadarVanMoveStart 55.0%
    ("vgatstab.aud", 7.1, "3fe7adf8df6b15d8d98d", "45e7d63ab82227b3560f"),  # GattlingTankMoveStart 55.0%
    ("vgatstad.aud", 7.1, "6881e34061b093a7de4e", "cb85ad4489324214e75e"),  # GattlingTankMoveStart 55.0%
    ("vradstaa.aud", 7.1, "d086f46da0c1fd6bf177", "7e0194e8576bdc28568a"),  # RadarVanMoveStart 55.0%
    ("bneutlo1a.aud", 7.1, "fd39af044324fea8a8da", "a05a194e33b9298454d5"),  # BuildingNeutronMissileHiss 55.0%
    ("vdaiweaa.wav", 5.8, "0d41f5fe9ac7be5d6bc9", "c7940896bcd486c53cd7"),  # CINE_DaisyCutterWeapon 60.0%
    ("vhumstad.aud", 5.8, "b811a905463d9751d1e5", "763e34f75ee307c4ad26"),  # HumveeMoveStart 60.0%
    ("vbatstab.aud", 5.8, "a10d7b791b6fc2a0f7c1", "03c6c6a6d964cba12cee"),  # BattleMasterTankMoveStart 60.0%
    ("vbatstaa.aud", 5.8, "7cae5f8d6c1bce7cad7d", "192022131b4a4198754a"),  # BattleMasterTankMoveStart 60.0%
    ("vhumstae.aud", 5.8, "b609c6d8905c082ecaa3", "2b42e26aa6f5222e5210"),  # HumveeMoveStart 60.0%
    ("vhumstac.aud", 5.8, "bdb1bcc0898c313053a1", "3e20a9b5d3ebbdbfcd76"),  # HumveeMoveStart 60.0%
    ("vdrastac.aud", 5.8, "2c98f33754a66e9a4522", "d81c08e1f3675de19bdf"),  # DragonTankMoveStart 60.0%
    ("iheuknib.wav", 5.8, "dd4803f86eb7a7e82f55", "9e6a7fca3bbe0efceea1"),  # HeroUSAKnifeAttack 60.0%
    ("iheuknia.wav", 5.8, "79fb3be99dd57e0e9bdf", "2f2a167508ce8e881c76"),  # HeroUSAKnifeAttack 60.0%
    ("vtomstaa.aud", 5.8, "9e1737613307fb6493e9", "c78af0f15e7ac0f4efc6"),  # TomahawkMoveStart 60.0%
    ("vbatstac.aud", 5.8, "1d3154a586c3d66f22b9", "035c6138355a88e6656b"),  # BattleMasterTankMoveStart 60.0%
    ("vdrastaa.aud", 5.8, "dd27d0b318bb4932fe69", "b220031f19f6ae608410"),  # DragonTankMoveStart 60.0%
    ("vhumstab.aud", 5.8, "861e2b596256b925540d", "1e3b14fa5671512f86fa"),  # HumveeMoveStart 60.0%
    ("vdrastad.aud", 5.8, "6af7a8858febc6f3e935", "0b05095d2fc689a767c1"),  # DragonTankMoveStart 60.0%
    ("vtomstab.aud", 5.8, "5687209b7ece082fe063", "d4fc63ab07f2c348275d"),  # TomahawkMoveStart 60.0%
    ("vhumstaa.aud", 5.8, "c31ef3ab6e0c138c2e39", "ea96643b958e84e886da"),  # HumveeMoveStart 60.0%
    ("vbomstaa.aud", 5.8, "dc46f377ebc5eb48406c", "d4dc3d94d9cbdaa749aa"),  # BombTruckMoveStart 60.0%
    ("vbomstab.aud", 5.8, "7a000dd96a2e112b9653", "a027c9fc8318134e8ab0"),  # BombTruckMoveStart 60.0%
    ("vdrastab.aud", 5.8, "e903e95cc4e66dddc1e7", "71b58f66bbaca8c0d4de"),  # DragonTankMoveStart 60.0%
    ("vbomstae.aud", 5.8, "017dedd33c4818e1309d", "98a9530d409951db0a23"),  # BombTruckMoveStart 60.0%
    ("vtomstac.aud", 5.8, "764dddf91dc7256921cc", "dbbf02a9a80c08db05b5"),  # TomahawkMoveStart 60.0%
    ("vbatstad.aud", 5.8, "dc15d94e88b49c76cc8b", "ca06517640c73bbd8934"),  # BattleMasterTankMoveStart 60.0%
    ("vbomstad.aud", 5.8, "102590d6fd47bfe1a21d", "92e19aeb5d34dbd22957"),  # BombTruckMoveStart 60.0%
    ("vbomstac.aud", 5.8, "3212f6f5d32aeb4529b9", "0b802cd3e69c62c6405d"),  # BombTruckMoveStart 60.0%
    ("irebweae.wav", 4.7, "41deedfb586ee9f607f8", "3c8c0df421df8994439c"),  # RebelWeapon 65.0%
    ("irebweab.wav", 4.7, "4afe8e5a4ec1c1aa0a30", "4eacaa76f997c496d536"),  # RebelWeapon 65.0%
    ("vavelo2b.wav", 4.7, "3750112625aa9a30e7f4", "90e735e384840765e486"),  # AvengerPaintWeaponLoop 65.0%
    ("vavelo2a.wav", 4.7, "987aa99628912fa4bd04", "6d99fba5d8e5d60a36bc"),  # AvengerPaintWeaponLoop 65.0%
    ("irebweaa.wav", 4.7, "a55f460b64d7ed787cd4", "fd26c778a5aa09a33527"),  # RebelWeapon 65.0%
    ("vpalstae.aud", 4.7, "5c068d5ebd8d0f6a04e7", "44b3936cff7800bc081e"),  # PaladinTankMoveStart 65.0%
    ("irebwead.wav", 4.7, "87994f63a165909d2d3d", "90ea601c850ee9d1a10f"),  # RebelWeapon 65.0%
    ("vscostad.aud", 4.7, "0a5c15d16264fb0a948c", "82a8cf1cac086908f582"),  # ScorpionTankMoveStart 65.0%
    ("irebweac.wav", 4.7, "f96a479acac9872890be", "1b08de6be0c69a905477"),  # RebelWeapon 65.0%
    ("vscostaa.aud", 4.7, "61dcaf38452ee22aa135", "edb3b8e98a96692ff3c2"),  # ScorpionTankMoveStart 65.0%
    ("vpalstab.aud", 4.7, "e9df573fbd6b0aa225ab", "40c53133b80ec73a8ca2"),  # PaladinTankMoveStart 65.0%
    ("vscostac.aud", 4.7, "50560eeb9d0707407a2b", "ebb5fb42f67abdb250f7"),  # ScorpionTankMoveStart 65.0%
    ("vscostab.aud", 4.7, "76878b316eebb70b5120", "a65c9bf627d1d0dbfa8d"),  # ScorpionTankMoveStart 65.0%
    ("vquastac.aud", 4.7, "87d2ffed335e940a304f", "758090ab4e555292401a"),  # QuadCannonMoveStart 65.0%
    ("vpalstaf.aud", 4.7, "2ef59879c525487cfa59", "b1a38ebe0dc81f83468b"),  # PaladinTankMoveStart 65.0%
    ("vtoxstab.aud", 4.7, "2851af5269e9cdbd0537", "c343fcee5babfcd81802"),  # ToxinTractorMoveStart 65.0%
    ("vpalstaa.aud", 4.7, "0c1d0e43007bcb01160b", "b7c5fa6d03f1aea31886"),  # PaladinTankMoveStart 65.0%
    ("vquastab.aud", 4.7, "52ac8fad7ce9cf31e3b6", "c09aeb683f3cd678eab8"),  # QuadCannonMoveStart 65.0%
    ("vpalstag.aud", 4.7, "86149b9982139d4c004f", "7ab4e47ba9916178a09d"),  # PaladinTankMoveStart 65.0%
    ("vcrustaa.aud", 4.7, "c0cded8dd3268d49e59f", "2ad3bb51200567c0b187"),  # CrusaderTankMoveStart 65.0%
    ("vscostae.aud", 4.7, "ab86bf39f3001b2638e4", "e68400abbef7db8deb74"),  # ScorpionTankMoveStart 65.0%
    ("vquastaa.aud", 4.7, "c1eb00fc7d53c0987e29", "5c542d787db416fcad13"),  # QuadCannonMoveStart 65.0%
    ("vpalstad.aud", 4.7, "9465bd636dcf40a20d39", "6ef5f12b6ad581e28df8"),  # PaladinTankMoveStart 65.0%
    ("vcrustad.aud", 4.7, "f51dadf3bdeb144a4506", "c7387667574dd8af5507"),  # CrusaderTankMoveStart 65.0%
    ("vcrustab.aud", 4.7, "790072812cedc1a194d8", "8dca0849eac2f7722cc9"),  # CrusaderTankMoveStart 65.0%
    ("vtoxstac.aud", 4.7, "8394ec5c0f0b2bef0e9f", "93ed43ac07334446af6a"),  # ToxinTractorMoveStart 65.0%
    ("vtoxstaa.aud", 4.7, "4f2030e52d34f47be842", "e2ce7bf899d78e724af4"),  # ToxinTractorMoveStart 65.0%
    ("vcrustac.aud", 4.7, "18449b5317d7bdd38a39", "c34433a26edf5a3c991a"),  # CrusaderTankMoveStart 65.0%
    ("vpalstac.aud", 4.7, "def4750f33860e295886", "67cd8bad93466a4c811c"),  # PaladinTankMoveStart 65.0%
    ("ucapture.aud", 3.6, "879b978c7ddfcb5c5d4d", "390fa5f43e329b0a731c"),  # CaptureTick 70.0%
    ("vnukstad.aud", 3.6, "6c1f780066b1539a3660", "68c4a653a0801c21a761"),  # NukeCannonMoveStart 70.0%
    ("gairraid.wav", 3.6, "186e545f37b0b4d3304e", "100e3b8e627069f1735a"),  # AirRaidSiren 70.0%
    ("vnukstac.aud", 3.6, "5be35e7b22dfee2b8f38", "5bf0ccaa015d4da08c66"),  # NukeCannonMoveStart 70.0%
    ("vtrostab.aud", 3.6, "a357b4b7d76467844758", "edc26dcca4c56d78416c"),  # DozerChinaMoveStart 70.0%
    ("gvehsnia.wav", 3.6, "8bafc4db081a8e3adeb7", "3ff7f64f4b3c76f22e53"),  # VehicleSnipeVictim 70.0%
    ("gvehsnia.aud", 3.6, "8bafc4db081a8e3adeb7", "3ff7f64f4b3c76f22e53"),  # VehicleSnipeVictim 70.0%
    ("gstealof.wav", 3.6, "6355f58a8d72f72de710", "384c9387c72a0d94f3ce"),  # StealthOff 70.0%
    ("gstealon.wav", 3.6, "69147936dd490cf115d0", "e82e082c0a55c3f37e23"),  # StealthOn 70.0%
    ("vtoxconc.wav", 3.6, "1e33ddb2bbf5f1afb2df", "ac162fbfa9db79b5a063"),  # ToxinTractorContaminate 70.0%
    ("vtrostac.aud", 3.6, "7e36dad43b765167552f", "b77f2348b9c7654fae0c"),  # DozerChinaMoveStart 70.0%
    ("vnukstaa.aud", 3.6, "571a136652d47d7587f2", "81047a8e7bda1f9b0550"),  # NukeCannonMoveStart 70.0%
    ("vtrostad.aud", 3.6, "311a724736b0b1863a36", "26a08a1a376c50d1c6eb"),  # DozerChinaMoveStart 70.0%
    ("vnukstab.aud", 3.6, "f243afdd31feb1dfdf51", "8605b2ce3351f88c5b7e"),  # NukeCannonMoveStart 70.0%
    ("vscustaa.aud", 3.6, "1ec5d67792ffb363a7b3", "19a034f03c92eb7e612d"),  # ScudLauncherMoveStart 70.0%
    ("vmarstaa.aud", 3.6, "05474f883b9a1479511d", "35e9811f116cf730ae33"),  # MarauderTankMoveStart 70.0%
    ("vtoxconb.wav", 3.6, "6762ab4269132215dcdb", "be57ffaf6296b798eaa4"),  # ToxinTractorContaminate 70.0%
    ("vmarstab.aud", 3.6, "9989717b3d972f33f012", "82fe3c48d853073ddd02"),  # MarauderTankMoveStart 70.0%
    ("vtoxcona.wav", 3.6, "58ed64626d0addd85663", "0e39f3f3f8f0bb17087d"),  # ToxinTractorContaminate 70.0%
    ("vscustac.aud", 3.6, "c58087580c4562057fc0", "d3d6c873be55313cfbfb"),  # ScudLauncherMoveStart 70.0%
    ("ggarentc.wav", 3.6, "4c18da40b67abdcfe8df", "b62a9be1b7a9d6cc10f7"),  # GarrisonEnter 70.0%
    ("vscustab.aud", 3.6, "6981dbc0154433498138", "4d90fff19ea0c374369c"),  # ScudLauncherMoveStart 70.0%
    ("vmarstac.aud", 3.6, "790cc6cecdf5350ca1be", "2bbb92e843ec5a28d370"),  # MarauderTankMoveStart 70.0%
    ("vtrostaa.aud", 3.6, "88dc74176ad80b96f20d", "519df6dec519145afca4"),  # DozerChinaMoveStart 70.0%
    ("vtoxlo2d.wav", 3.6, "6022f02f26bc7ac989a2", "3f0d1ea2c67cdb1ab0ce"),  # ToxinTractorWeaponLoop 70.0%
    ("vtoxlo2b.wav", 3.6, "7aac1495a063df178744", "2353bb532bb65ee87507"),  # ToxinTractorWeaponLoop 70.0%
    ("ggarentb.wav", 3.6, "97c3903015db4d3e343b", "1caf7075529aaeebbc7b"),  # GarrisonEnter 70.0%
    ("vtoxlo2c.wav", 3.6, "3c2f02be6ad0265eb892", "7acbd78de705ea7b7606"),  # ToxinTractorWeaponLoop 70.0%
    ("vtoxlo2a.wav", 3.6, "6442b86b36cb9063710f", "e29de3c27aa0e3d30aef"),  # ToxinTractorWeaponLoop 70.0%
    ("ihacseta.aud", 3.6, "9a9dd5b2413adae22aa6", "73592db772b5378ab0fd"),  # HackerUnpack 70.0%
)


def sha(data):
    return hashlib.sha256(data).hexdigest()[:20]


def decode(sq, data):
    """the shared decoders, plus 8 bit mono PCM (nine of the Generals clips)"""
    if data[:4] == b"RIFF":
        i = data.find(b"fmt ")
        tag, channels, rate = struct.unpack_from("<HHI", data, i + 8)
        if tag == 1 and channels == 1 and struct.unpack_from("<H", data, i + 22)[0] == 8:
            j = data.find(b"data", i)
            raw = data[j + 8:j + 8 + struct.unpack_from("<I", data, j + 4)[0]]
            return rate, sq.array("h", ((b - 128) * 256 for b in raw))
        return sq.decode_wav(data)
    return sq.decode_aud(data)


def scaled(data, db):
    spec = importlib.util.spec_from_file_location("sq", PROJ / "tools" / "wire-radio-squelch.py")
    sq = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(sq)
    rate, pcm = decode(sq, data)
    g = 10 ** (-db / 20)
    return sq.pcm_wav(rate, sq.array("h", (int(round(s * g)) for s in pcm)))


def swap_in(path, data):
    """written beside the clip and renamed over it, so a stopped run leaves the old clip or the new one, never a part of one"""
    tmp = path.with_name(path.name + ".writing")
    tmp.write_bytes(data)
    tmp.replace(path)


def main():
    ap = argparse.ArgumentParser()
    g = ap.add_mutually_exclusive_group(required=True)
    for f in ("check", "apply", "verify", "revert"):
        g.add_argument("--" + f, action="store_true")
    a = ap.parse_args()
    if (a.apply or a.revert) and not os.environ.get("GENERALS_ARCH"):
        print("refused: a write names its tree in GENERALS_ARCH (there is no default)")
        return 2
    tree = pathlib.Path(os.environ.get("GENERALS_ARCH") or LIVE).resolve()
    print("tree", tree)
    if (a.apply or a.revert) and tree == LIVE.resolve() and not os.environ.get("SOUNDMIX1222_LIVE_HOLD"):
        print("refused: live needs SOUNDMIX1222_LIVE_HOLD")
        return 2
    state = {"original": [], "applied": [], "other": []}
    for name, db, before, after in TABLE:
        f = tree / BITS / name
        data = f.read_bytes() if f.is_file() else b""
        h = sha(data)
        state["original" if h == before else "applied" if h == after else "other"].append((f, data, db, before, after))
    for f, data, _, _, _ in state["other"]:
        print("CHANGED, %s: %s" % ("missing" if not data else "neither the original nor this tool's output", f.name))
    print("%d clips: %d original, %d scaled, %d other" % (len(TABLE), len(state["original"]), len(state["applied"]), len(state["other"])))
    if a.check:
        return 1 if state["other"] else 0
    if a.verify:
        ok = len(state["applied"]) == len(TABLE)
        print("verified: applied" if ok else "NOT APPLIED")
        return 0 if ok else 1
    if state["other"]:
        print("FAILED: a clip is neither the original nor this tool's output; nothing written. The kept originals are in", ORIGINALS)
        return 1
    if a.apply:
        ORIGINALS.mkdir(parents=True, exist_ok=True)
        baked = []
        for f, data, db, before, after in state["original"]:
            kept = ORIGINALS / (before + ".clip")
            if not kept.is_file() or sha(kept.read_bytes()) != before:
                swap_in(kept, data)
            new = scaled(kept.read_bytes(), db)
            if sha(new) != after:
                print("refused: %s does not bake to the bytes the table says; nothing written" % f.name)
                return 1
            baked.append((f, new))
        for f, new in baked:
            swap_in(f, new)
        print("applied: %d clips" % len(baked))
        return 0
    # revert: every kept original is read and checked before the first write, and every clip is compared with it afterwards
    kept = {}
    for f, _, _, before, _ in state["applied"]:
        k = ORIGINALS / (before + ".clip")
        if not k.is_file() or sha(k.read_bytes()) != before:
            print("FAILED: no good kept original for %s; nothing written" % f.name)
            return 1
        kept[f] = k.read_bytes()
    for f, data in kept.items():
        swap_in(f, data)
    for name, _, before, _ in TABLE:
        if sha((tree / BITS / name).read_bytes()) != before:
            print("FAILED: %s is not the original after the revert" % name)
            return 1
    print("reverted: %d clips; all %d compared with their originals" % (len(kept), len(TABLE)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
