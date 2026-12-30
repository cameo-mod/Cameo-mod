"""How many short-reach units (under 2 cells) can strike at once. Rule and assumptions: checks/melee.md, written before any result.
The enemy stands as a disc, the attackers fill the half ring of their reach on the side that faces them."""
import numpy as np
def room(enemies, enemy_density, own_density, reach):
    R = np.sqrt(np.maximum(enemies, 0) / (np.pi * enemy_density)); return own_density * (np.pi / 2) * (2 * R * reach + reach ** 2)
def share(count, on, short, reach, dens, enemy, axis=-1):
    """Share of the short-reach units of each army (rows) that find room, against the enemy army (rows)."""
    m = count * on * short; n = m.sum(axis); e = enemy.sum(axis); ed = e / np.maximum((enemy / dens).sum(axis), 1e-9); r = (m * reach).sum(axis) / np.maximum(n, 1e-9); d = n / np.maximum((m / dens).sum(axis), 1e-9)
    return np.where(n > 1e-9, np.minimum(1.0, room(e, np.maximum(ed, 1e-3), d, r) / np.maximum(n, 1e-9)), 1.0)
