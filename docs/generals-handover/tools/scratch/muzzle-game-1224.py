"""Stand-in for a module that makes long renders wait until the computer is free. Put your own rule here."""


import pathlib

SEEN = pathlib.Path(__file__).with_name("player-last-seen.txt")


def player_is_playing():
    return None


def player_playing():
    return None


def player_hold():
    return None
