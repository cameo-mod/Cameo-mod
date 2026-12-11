"""Shared bounded map scan for weapon-identity regressions."""
import hashlib
import re
import zipfile


# The Army Men content pack (7c99de0c3, 2026-10-16) reuses four weapons that the
# frozen owner fixtures bind to a single canonical actor. These exact
# (consumer actor, weapon) pairs are the reviewed foreign consumers; any other
# actor that uses an owned weapon still fails the single-owner checks.
REVIEWED_ARMYMEN_CONSUMERS = frozenset({
    ('army_grenadier', 'ra1_soviets_grenadier_grenade'),
    ('army_plane', 'ra1_soviets_yakscoutplane_napalm_bomb'),
    ('army_lunar_buggy', 'td_nod_reconbike_rocket'),
    ('army_sniper', 'ra1_allies_alliedsniper_lightsniper'),
})


def historical_json_sha256(path):
    """SHA-256 of a frozen comparison file in the CRLF form its fixture hash was recorded in.

    .gitattributes now enforces LF on checkout, so the working-tree bytes differ from the
    recorded bytes by line endings only. Canonicalising both ways keeps the pin exact on
    every other byte (a content edit still changes the digest)."""
    data = path.read_bytes().replace(b'\r\n', b'\n').replace(b'\n', b'\r\n')
    return hashlib.sha256(data).hexdigest()


def assert_owned_dependency_consumers(test, rules, routes):
    """Follow all resolved actor references, inheritance and nested weapon links."""
    keys = set(rules.weapons)
    owners = {weapon: set() for weapon in keys}

    def references(node):
        for child in node.children:
            yield from (value.strip() for value in child.value.split(',') if value.strip() in keys)
            yield from references(child)

    graph = {weapon: set(references(node)) for weapon, node in rules.weapons.items()}
    for actor in rules.actors:
        if not actor.startswith('^'):
            for weapon in references(rules.resolve(actor)):
                owners[weapon].add(actor)
    while True:
        count = sum(map(len, owners.values()))
        for weapon, dependencies in graph.items():
            for dependency in dependencies:
                owners[dependency].update(owners[weapon])
        if count == sum(map(len, owners.values())):
            break
    for actor, route in routes.items():
        for weapon in route.values():
            test.assertEqual(owners[weapon], {actor}, weapon)


def assert_owned_weapon_consumers(test, rules, routes):
    """Check concrete ownership and every raw active value, including abstracts."""
    owners = {new: actor for actor, route in routes.items() for new in route.values()}
    old = {name.casefold() for route in routes.values() for name in route}
    test.assertTrue(old, "Owner routes must not be empty")
    for actor in rules.actors:
        if actor.startswith('^'):
            continue
        for trait in rules.resolve(actor).children:
            name = trait.get('Weapon')
            test.assertNotIn((name or '').casefold(), old)
            if name in owners and (actor, name) not in REVIEWED_ARMYMEN_CONSUMERS:
                test.assertEqual(actor, owners[name])

    def walk(node):
        test.assertFalse(old & {v.strip().casefold() for v in node.value.split(',')}, node.key)
        for child in node.children:
            walk(child)

    for node in list(rules.actors.values()) + list(rules.weapons.values()):
        walk(node)


def assert_no_old_weapon_names(test, root, names):
    names = tuple(names)
    test.assertTrue(names, "Weapon-name inventory must not be empty")
    pattern = re.compile(r'(?i)(?<![A-Za-z0-9_])(?:' + '|'.join(re.escape(n) for n in names) + r')(?![A-Za-z0-9_])')
    directory = root / 'mods/cameo/maps'
    maps = list(directory.rglob('*.oramap'))
    test.assertTrue(maps, "Expected bundled map archives")
    for path in maps:
        with zipfile.ZipFile(path) as archive:
            for entry in archive.infolist():
                if entry.filename.lower().endswith(('.yaml', '.lua')):
                    test.assertLessEqual(entry.file_size, 10_000_000)
                    test.assertIsNone(pattern.search(archive.read(entry).decode('utf-8-sig')), str(path))
    for path in directory.rglob('*'):
        if path.is_file() and path.suffix.lower() in ('.yaml', '.lua'):
            test.assertIsNone(pattern.search(path.read_text(encoding='utf-8-sig')), str(path))
