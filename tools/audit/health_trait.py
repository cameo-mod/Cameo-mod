"""Which trait carries an actor's HP.

`GeneralsHealthInfo` derives from `HealthInfo`, so the engine accepts either; a
tool that asks for "Health" alone sees every Generals actor as having none.
"""
from __future__ import annotations

from miniyaml import Node

HEALTH_TRAITS = ("Health", "GeneralsHealth")


def health_trait(node: Node) -> str:
    """Key of the HP trait on this resolved actor; "Health" when it has neither."""
    for key in HEALTH_TRAITS:
        if node.child(key) is not None:
            return key
    return HEALTH_TRAITS[0]
