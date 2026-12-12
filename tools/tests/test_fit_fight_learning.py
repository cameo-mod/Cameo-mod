import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import fit_fight_learning as fit


def engagement(record_id, *, faction="td_gdi", enemy="td_nod", public=True, fingerprint="deadbeef", killed=60, lost=40, milli=500, kind=None):
    row = {
        "schema": "engagement/2", "record": "engagement", "record_id": record_id,
        "faction": faction, "enemy_faction": enemy, "enemy_faction_public": public,
        "balance": {"fingerprint": fingerprint},
        "seen": {"start": {"own_committed_value": 100, "own_defence_value": 0,
                              "enemy_unit_value": 100, "predicted_enemy_surviving_permille": 500,
                              "predicted_ratio_milli": milli}},
        "outcome": {"enemy_killed_value": killed, "own_lost_value": lost},
    }
    if kind is not None:
        row["kind"] = kind
    return row


def labelled_rows(good_milli, bad_milli, *, good=8, bad=8, fill=fit.THRESHOLD_MIN, bad_kind=None, bad_lost=80):
    """Good fights (killed 60, lost 40) at good_milli, bad fights (killed 10, lost bad_lost of 100 committed) at bad_milli, padded with good rows to the threshold minimum."""
    rows = [engagement(f"g{i}", milli=m, killed=60, lost=40) for i, m in enumerate(good_milli for _ in range(good))]
    rows += [engagement(f"b{i}", milli=bad_milli, killed=10, lost=bad_lost, kind=bad_kind) for i in range(bad)]
    rows += [engagement(f"f{i}", milli=good_milli, killed=60, lost=40) for i in range(max(0, fill - len(rows)))]
    return rows


def test_duplicate_private_and_wrong_schema_rows_do_not_make_an_exact_fit():
    one = engagement("g|seat_1|1")
    rows = [one] * fit.THRESHOLD_MIN
    rows += [engagement(f"p{i}", faction="PrivatePlayerName") for i in range(fit.THRESHOLD_MIN)]
    rows += [dict(engagement(f"bad{i}"), schema="wrong") for i in range(fit.THRESHOLD_MIN)]
    assert fit.fit(rows) == {}


def test_public_rows_need_independent_ids_and_effective_value_has_a_250_floor():
    rows = [engagement(f"g|seat_1|{i}") for i in range(fit.CALIBRATION_MIN)]
    fitted = fit.fit(rows)
    assert fitted["td_gdi__vs__td_nod"][1] is not None
    assert fitted["td_gdi__vs__td_nod"][2] is None

    rows.extend(engagement(f"g|seat_1|{i}") for i in range(fit.CALIBRATION_MIN, fit.EFFECTIVE_VALUE_MIN))
    fitted = fit.fit(rows)
    assert 500 <= fitted["td_gdi__vs__td_nod"][2] <= 2000


def test_hidden_enemy_is_pooled_above_exact_matchup():
    rows = [engagement(f"g|seat_1|{i}", public=False) for i in range(fit.THRESHOLD_MIN)]
    fitted = fit.fit(rows)
    assert "td_gdi__vs__td_nod" not in fitted
    assert fitted["td_gdi"][0] == fit.THRESHOLD_MIN

def test_tier01_retreat_is_a_multiplier_of_the_reference_and_engage_follows():
    # TIER-01 D1: an observed 50% retreat (ratio 500 milli) at the reference tier value 50 is a multiplier of 100,
    # and the engage margin of a 100 multiplier is the runtime default 150.
    rows = [engagement(f"g|seat_1|{i}") for i in range(fit.THRESHOLD_MIN)]
    n, _, _, retreat, engage = fit.fit(rows)["td_gdi__vs__td_nod"]
    assert fit.REFERENCE_RETREAT_PCT == 50
    assert (retreat, engage) == (100, 150)
    text = fit.render({"td_gdi": (n, None, None, retreat, engage)})
    assert "	RetreatMultPct@td_gdi: 100" in text and "RetreatRatioPct@" not in text and "	Schema: 1" in text


def test_tier01_multiplier_and_engage_are_clamped():
    def at(milli):
        # Good and bad fights share one ratio: the only candidate cutoff is that ratio (capped to 1..100 percent).
        rows = labelled_rows(milli, milli)
        return fit.fit(rows)["td_gdi__vs__td_nod"][3:]
    assert at(2000) == (200, 200)
    assert at(0) == (2, 101)


def test_tier01_multiplier_is_clamped_when_the_reference_is_lower(monkeypatch):
    # The observation cap (1..100) keeps the multiplier inside 0..200 at reference 50; the clamp guards a lower reference.
    monkeypatch.setattr(fit, "REFERENCE_RETREAT_PCT", 25)
    assert fit.fit(labelled_rows(2000, 2000))["td_gdi__vs__td_nod"][3:] == (200, 150)


def test_threshold_follows_the_outcomes_not_the_predicted_ratio():
    # Good fights at 80 percent, bad fights at 30 percent: engage at or above 80, retreat below -> 80 percent = multiplier 160.
    fitted = fit.fit(labelled_rows(800, 300))["td_gdi__vs__td_nod"]
    assert fitted[3] == 160 and fitted[4] == 100 + 160 * 50 // 100
    # Moving the bad fights lower changes nothing: 80 is still the lowest observed ratio that separates them.
    assert fit.fit(labelled_rows(800, 100))["td_gdi__vs__td_nod"][3] == 160
    # Same predicted ratios with the outcomes swapped (bad fights at the HIGH ratio): the cutoff is the low one, 30 percent = 60.
    assert fit.fit(labelled_rows(300, 800))["td_gdi__vs__td_nod"][3] == 60


def test_no_loss_signal_means_the_reference_not_the_bots_own_prediction():
    # Only good fights, however high their predicted ratio: nothing says the old threshold was wrong.
    rows = [engagement(f"g{i}", milli=900) for i in range(fit.THRESHOLD_MIN)]
    assert fit.fit(rows)["td_gdi__vs__td_nod"][3] == 100


def test_evidence_floor_is_five_good_and_five_bad():
    four_bad = fit.fit(labelled_rows(800, 300, bad=fit.MIN_LABELS - 1))["td_gdi__vs__td_nod"][3]
    five_bad = fit.fit(labelled_rows(800, 300, bad=fit.MIN_LABELS))["td_gdi__vs__td_nod"][3]
    assert four_bad == 100 and five_bad == 160


def test_defend_fights_and_small_losses_carry_no_label():
    assert fit.fit(labelled_rows(800, 300, bad_kind="defend"))["td_gdi__vs__td_nod"][3] == 100
    # Lost 20 of 100 committed (< 25 percent) while killing less: noise, no label.
    assert fit.fit(labelled_rows(800, 300, bad_lost=20))["td_gdi__vs__td_nod"][3] == 100


def test_ties_go_to_the_cutoff_nearest_the_reference():
    # good at 40 and 80, bad at 60: cutoffs 40 and 80 both classify 10 of 15; 40 is nearer 50.
    rows = [engagement(f"a{i}", milli=400) for i in range(5)] + [engagement(f"c{i}", milli=800) for i in range(5)]
    rows += [engagement(f"b{i}", milli=600, killed=10, lost=80) for i in range(5)]
    # Unlabelled filler (lost 10 of 100 committed, below the noise floor) lifts the scope to the engagement minimum without adding labels.
    rows += [engagement(f"f{i}", milli=500, killed=5, lost=10) for i in range(fit.THRESHOLD_MIN)]
    assert fit.fit(rows)["td_gdi__vs__td_nod"][3] == 40 * 100 // 50
