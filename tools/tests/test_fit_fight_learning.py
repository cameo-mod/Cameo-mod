import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import fit_fight_learning as fit


def engagement(record_id, *, faction="td_gdi", enemy="td_nod", public=True, fingerprint="deadbeef", killed=60, lost=40, milli=500, kind="field", close_reason="quiet", skirmish=False, surviving=500):
    row = {
        "schema": "engagement/2", "record": "engagement", "record_id": record_id,
        "faction": faction, "enemy_faction": enemy, "enemy_faction_public": public,
        "balance": {"fingerprint": fingerprint},
        "seen": {"start": {"own_committed_value": 100, "own_defence_value": 0,
                              "enemy_unit_value": 100, "predicted_enemy_surviving_permille": surviving,
                              "predicted_ratio_milli": milli}},
        "outcome": {"enemy_killed_value": killed, "own_lost_value": lost},
    }
    row.update({"kind": kind, "close_reason": close_reason, "skirmish": skirmish})
    return row


def labelled_rows(good_milli, bad_milli, *, good=8, bad=8, fill=fit.THRESHOLD_MIN, bad_kind="field", bad_lost=80, bad_close="quiet", bad_skirmish=False):
    """Good fights (killed 60, lost 40) at good_milli, bad fights (killed 10, lost bad_lost of 100 committed) at bad_milli, padded with good rows to the threshold minimum."""
    rows = [engagement(f"g{i}", milli=m, killed=60, lost=40) for i, m in enumerate(good_milli for _ in range(good))]
    rows += [engagement(f"b{i}", milli=bad_milli, killed=10, lost=bad_lost, kind=bad_kind, close_reason=bad_close, skirmish=bad_skirmish) for i in range(bad)]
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
    rows = labelled_rows(500, 500)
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


def test_no_loss_signal_means_no_row_not_the_reference_and_not_a_parent():
    # Only good fights, however high their ratio: nothing says the old threshold was wrong, and nothing is substituted.
    rows = [engagement(f"g{i}", milli=900) for i in range(fit.THRESHOLD_MIN)]
    fitted = fit.fit(rows)["td_gdi__vs__td_nod"]
    assert fitted[3] is None and fitted[4] is None
    assert "RetreatMultPct" not in fit.render({"td_gdi": (fitted[0], None, None, None, None)})


def test_evidence_floor_is_five_good_and_five_bad_and_a_thin_scope_takes_no_parent_pull():
    four = fit.fit(labelled_rows(800, 300, bad=fit.MIN_LABELS - 1))
    five = fit.fit(labelled_rows(800, 300, bad=fit.MIN_LABELS))
    assert four["td_gdi__vs__td_nod"][3] is None and five["td_gdi__vs__td_nod"][3] == 160
    # The same evidence in every scope of the chain; no scope borrows another's value.
    assert all(v[3] is None for v in four.values())


def test_no_faction_family_scope_and_no_shrinkage_between_scopes():
    fitted = fit.fit(labelled_rows(800, 300))
    assert set(fitted) == {"td_gdi__vs__td_nod", "td_gdi", "any"}
    # Each scope is its own full-scale estimate from its own labels.
    assert {v[3] for v in fitted.values()} == {160}


def test_labels_of_every_balance_fingerprint_are_pooled():
    # Two rebalances: 8 bad + 8 good under each. A single-cohort fit would have 8+8 labels each, still above the floor;
    # use 3 bad + 8 good per cohort so only the pooled set (6 bad) reaches the floor.
    rows = (labelled_rows(800, 300, bad=3, good=8, fill=fit.THRESHOLD_MIN, bad_lost=80)
            + [dict(r, balance={"fingerprint": "cafebabe"}, record_id="c" + r["record_id"]) for r in labelled_rows(800, 300, bad=3, good=8, fill=fit.THRESHOLD_MIN)])
    assert fit.fit(rows)["td_gdi__vs__td_nod"][3] == 160


def test_defend_unknown_kind_skirmish_stalemate_and_cut_off_fights_carry_no_label():
    for kwargs in ({"bad_kind": "defend"}, {"bad_kind": "mystery"}, {"bad_skirmish": True}, {"bad_close": "match_end"}, {"bad_close": ""}):
        assert fit.fit(labelled_rows(800, 300, **kwargs))["td_gdi__vs__td_nod"][3] is None, kwargs
    # Lost 20 of 100 committed (< 25 percent) while killing less: noise, no label.
    assert fit.fit(labelled_rows(800, 300, bad_lost=20))["td_gdi__vs__td_nod"][3] is None
    # A no-loss stalemate is a skirmish row from the producer (skirmish true): unlabelled even though kills 0 >= lost 0.
    stalemate = [engagement(f"s{i}", killed=0, lost=0, skirmish=True) for i in range(fit.THRESHOLD_MIN)]
    assert fit.fit(stalemate)["td_gdi__vs__td_nod"][3] is None
    # A row without the producer fields (old shape) is not trusted.
    legacy = [dict(r) for r in labelled_rows(800, 300)]
    for r in legacy:
        r.pop("skirmish")
    assert fit.fit(legacy)["td_gdi__vs__td_nod"][3] is None


def test_the_ratio_is_the_runtime_decision_variable_and_other_prediction_fields_do_not_matter():
    # Same logged start ratio and outcomes, a different surviving prediction (a different bot opinion of the fight): identical result.
    a = fit.fit(labelled_rows(800, 300))
    b = fit.fit([dict(r, seen={"start": dict(r["seen"]["start"], predicted_enemy_surviving_permille=100)}) for r in labelled_rows(800, 300)])
    assert a == b
    # The start ratio the runtime thresholds (milli) moves the cutoff.
    assert fit.fit(labelled_rows(600, 300))["td_gdi__vs__td_nod"][3] == 120


def test_ties_go_to_the_cutoff_nearest_the_reference():
    # good at 40 and 80, bad at 60: cutoffs 40 and 80 both classify 10 of 15; 40 is nearer 50.
    rows = [engagement(f"a{i}", milli=400) for i in range(5)] + [engagement(f"c{i}", milli=800) for i in range(5)]
    rows += [engagement(f"b{i}", milli=600, killed=10, lost=80) for i in range(5)]
    # Unlabelled filler (lost 10 of 100 committed, below the noise floor) lifts the scope to the engagement minimum without adding labels.
    rows += [engagement(f"f{i}", milli=500, killed=5, lost=10) for i in range(fit.THRESHOLD_MIN)]
    assert fit.fit(rows)["td_gdi__vs__td_nod"][3] == 40 * 100 // 50
