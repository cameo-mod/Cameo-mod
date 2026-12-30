// The group solver's copy (groups51): the same battle, the unit inside may be one the army does not contain (its own money is zero).
// mixed_prices.py's battle of one row (unit i inside the standard army against the full standard army), compiled.
// exact = 0: the extra bodies in a blast as mixed_prices.py counts them (one middle area per attacker);
// exact = 1: the area against each target (the one line under test).
// Built with: rustc -O -C target-cpu=native --crate-type cdylib battle.rs -o battle.dll

const PI: f64 = std::f64::consts::PI;

fn share(count: &[f64], on: &[bool], short: &[bool], reach: &[f64], dens: &[f64], enemy: &[f64]) -> f64 {
    // front.py's share(), for one row
    let (mut n, mut r, mut dd) = (0.0, 0.0, 0.0);
    for k in 0..count.len() {
        if on[k] && short[k] {
            let m = count[k];
            n += m;
            r += m * reach[k];
            dd += m / dens[k];
        }
    }
    let mut e = 0.0;
    let mut es = 0.0;
    for k in 0..enemy.len() { e += enemy[k]; es += enemy[k] / dens[k]; }
    if !(n > 1e-9) { return 1.0; }
    let ed = (e / es.max(1e-9)).max(1e-3);
    let r = r / n.max(1e-9);
    let d = n / dd.max(1e-9);
    let big_r = (e.max(0.0) / (PI * ed)).sqrt();
    (d * (PI / 2.0) * (2.0 * big_r * r + r * r) / n.max(1e-9)).min(1.0)
}

/// n: units; i: the unit inside; kt, kb (K/LA), area (A x dens of the target), can: n*n row attacker, column target.
/// wide: per attacker, the middle of area over targets. Returns share of money left, own army minus standard.
#[no_mangle]
pub unsafe extern "C" fn battle(n: usize, i: usize, price: f64, cost: *const f64, kt: *const f64, kb: *const f64, area: *const f64, wide: *const f64, can: *const u8,
    reach: *const f64, start: *const f64, dens: *const f64, n0: *const f64, budget: f64, frac: f64, exact: i32, short_in: *const u8, fine: i32) -> f64 {  // short_in: reach under 2 cells and on the ground; fine: time steps this many times smaller (mixed_prices.py --fine)
    let s = |p: *const f64, m: usize| std::slice::from_raw_parts(p, m);
    let (cost, kt, kb, area, wide, reach, start, dens, n0) = (s(cost, n), s(kt, n * n), s(kb, n * n), s(area, n * n), s(wide, n), s(reach, n), s(start, n), s(dens, n), s(n0, n));
    let can = std::slice::from_raw_parts(can, n * n);
    let mut x: Vec<f64> = n0.iter().map(|v| v * (1.0 - frac)).collect();
    let mut y: Vec<f64> = n0.to_vec();
    let mut e = frac * budget / price;
    let mut t = 0.0f64;
    let short: Vec<bool> = std::slice::from_raw_parts(short_in, n).iter().map(|&q| q != 0).collect();
    let f_ = fine as f64;
    let (mut on, mut fx, mut fy) = (vec![false; n], vec![0.0; n], vec![0.0; n]);
    let (mut vx, mut vy, mut by, mut bx) = (vec![0.0; n], vec![0.0; n], vec![0.0; n], vec![0.0; n]);
    let (mut hy, mut hx, mut tot) = (vec![0.0; n], vec![0.0; n], vec![0.0; n]);
    let money = |v: &[f64]| -> f64 { v.iter().zip(cost).map(|(a, c)| a * c).sum() };
    for _ in 0..90 * fine {
        for k in 0..n { on[k] = t >= start[k]; }
        let oni = t >= start[i];
        let (mut bodies_y, mut bodies_x) = (0.0, e);
        for k in 0..n {
            vy[k] = y[k] * cost[k];
            vx[k] = x[k] * cost[k];
            bodies_y += y[k];
            bodies_x += x[k];
            fx[k] = if on[k] { x[k] } else { 0.0 };
            fy[k] = if on[k] { y[k] } else { 0.0 };
        }
        let mut fe = if oni { e } else { 0.0 };
        for k in 0..n {
            let row = &can[k * n..k * n + n];
            let (mut a, mut b) = (0.0, 0.0);
            for j in 0..n { if row[j] != 0 { a += vy[j]; b += vx[j]; } }
            if row[i] != 0 { b += e * price; }
            by[k] = a.max(1e-6);
            bx[k] = b.max(1e-6);
        }
        // front-rank limit
        tot.copy_from_slice(&x);
        tot[i] += e;
        let sx = share(&tot, &on, &short, reach, dens, &y);
        let sy = share(&y, &on, &short, reach, dens, &tot);
        for k in 0..n { if short[k] { fx[k] *= sx; fy[k] *= sy; } }
        if short[i] { fe *= sx; }
        let caught_y = (bodies_y - 1.0).max(0.0);
        let caught_x = (bodies_x - 1.0).max(0.0);
        for j in 0..n { hy[j] = 0.0; hx[j] = 0.0; }
        let mut hit_e = 0.0;
        for k in 0..=n {
            // k < n: the standard shares of each army; k == n: the unit inside (it shoots only at the full standard army)
            let (row, ay, ax) = if k < n { (k, fx[k] / by[k], fy[k] / bx[k]) } else { (i, fe / by[i], 0.0) };
            if ay == 0.0 && ax == 0.0 { continue; }
            let kr = &kt[row * n..row * n + n];
            let br = &kb[row * n..row * n + n];
            let ar = &area[row * n..row * n + n];
            let ex = exact != 0;
            let (my, mx) = (caught_y.min(wide[row]), caught_x.min(wide[row]));
            for j in 0..n {
                let ey = if ex { caught_y.min(ar[j]) } else { my };
                let exx = if ex { caught_x.min(ar[j]) } else { mx };
                hy[j] += ay * (kr[j] + ey * br[j]);
                hx[j] += ax * (kr[j] + exx * br[j]);
            }
            if ax != 0.0 {
                let exx = if ex { caught_x.min(ar[i]) } else { mx };
                hit_e += ax * (kr[i] + exx * br[i]);
            }
        }
        for j in 0..n { hy[j] *= vy[j]; hx[j] *= vx[j]; }
        hit_e *= e * price;
        let mut rate = hit_e / e.max(1e-6);
        for j in 0..n { rate = rate.max(hy[j] / y[j].max(1e-6)).max(hx[j] / x[j].max(1e-6)); }
        let dt = if rate > 0.0 {
            let ry = money(&hy) / vy.iter().sum::<f64>().max(1e-6);
            let rx = (money(&hx) + hit_e * price) / (vx.iter().sum::<f64>() + e * price).max(1e-6);
            (0.35 / ry.max(rx).max(1e-6) * 0.15 / f_).min(2.0 / f_)
        } else { 1.0 / f_ };
        for j in 0..n {
            y[j] = (y[j] - hy[j] * dt).max(0.0);
            x[j] = (x[j] - hx[j] * dt).max(0.0);
        }
        e = (e - hit_e * dt).max(0.0);
        t += dt;
        let lx = (money(&x) + e * price) / budget;
        let ly = money(&y) / budget;
        if !(lx.min(ly) > 0.3) { break; }
    }
    (money(&x) + e * price) / budget - money(&y) / budget
}
