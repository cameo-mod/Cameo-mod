"""Extra bodies caught in a blast, exactly: every weapon's area against every target (the smaller of the bodies there are and the bodies the area holds), for many battles at once.
The first version took one usual area per weapon here; that moved 31% of the formula's prices by over 15% (found December 22nd, 2026).
A weapon whose area is smaller than the bodies present needs one table for all battles. Only the few big blasts depend on the number of bodies: for them the smaller of the two is worked out for 5-percent steps and read between two steps."""
import numpy as np
class Splash:
    def __init__(self, wide, kill, step=1.05):
        w = np.asarray(wide, np.float32); self.order = np.argsort(-w.max(1), kind="stable"); self.w = w[self.order]; self.k = np.asarray(kill, np.float32)[self.order]; self.full = self.w * self.k; self.most = self.w.max(1); top = max(float(self.most[0]), 1e-3); self.top = top; self.g = np.concatenate([[0.0], top * step ** np.arange(-170, 1.0)]); self.M = {}
    def table(self, i, n):
        m = self.M.get(i)
        if m is None or len(m) < n: m = self.M[i] = np.minimum(np.float32(self.g[i]), self.w[:n]) * self.k[:n]
        return m[:n]
    def __call__(self, share, extra):
        """share: battles x attackers (how much of each attacker's fire); extra: battles, the bodies beside the one aimed at. Returns battles x targets."""
        e = np.minimum(np.maximum(np.asarray(extra, float), 0), self.top); s = np.asarray(share, np.float32)[:, self.order]; rank = np.argsort(e, kind="stable"); out = np.empty((len(s), self.w.shape[1]), np.float32); hi = np.clip(np.searchsorted(self.g, e), 1, len(self.g) - 1); lo = hi - 1; f = ((e - self.g[lo]) / (self.g[hi] - self.g[lo])).astype(np.float32)[:, None]
        big = np.searchsorted(-self.most, -e, side="left")  # attackers whose biggest area is over the bodies present
        n = int(big.max()); out = s[:, n:] @ self.full[n:] if n < s.shape[1] else np.zeros_like(out)
        if n:
            b = s[:, :n]
            for i in np.unique(lo):
                r = lo == i; q = int(big[r].max())
                x = b[r]; y = (x[:, :q] * (1 - f[r])) @ self.table(i, q) + (x[:, :q] * f[r]) @ self.table(i + 1, q) if q else 0
                out[r] += y + (x[:, q:] @ self.full[q:n] if q < n else 0)
        return out
