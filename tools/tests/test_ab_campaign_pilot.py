import pathlib, sys, tempfile, unittest
ROOT=pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/"tools"/"ai"))
import ab_campaign_pilot as pilot
import apply_increment_switches as increment

def manifest():
 baseline=ROOT/"tools/tests/fixtures/ab_campaign_baseline.json"
 _,groups,_=increment.load_spec(ROOT/"tools/ai/increment_switches.yaml")
 tools={"driver_analyzer":ROOT/"tools/ai/ab_campaign_pilot.py","campaign_runner":ROOT/"tools/ai/campaign_runner.py","batch_runner":ROOT/"tools/ai/run_ai_match_batch.py","switch_applier":ROOT/"tools/ai/apply_increment_switches.py"}
 return {"schema":1,"switch":pilot.SWITCH,"execution_approved":False,"pairs_per_setup":2,"team_size_scope":[1,2,3,4],"arm_bot_types":{"control":"hard_control","treatment":"hard_treatment"},"baseline_manifest_path":"tools/tests/fixtures/ab_campaign_baseline.json","baseline_manifest_sha256":pilot.text_sha(baseline),"pins":{"source_commit":pilot.PINNED_SOURCE_COMMIT,"engine_version":pilot.PINNED_ENGINE_VERSION},"switch_patch_sha256":increment.group_patch_sha256(groups[pilot.SWITCH]),"baseline_ai_payload_sha256":pilot.ai_payload_sha(ROOT),"treatment_ai_payload_sha256":pilot.ai_payload_sha(ROOT,pilot.SWITCH),"tool_hash_algorithm":pilot.TOOL_HASH_ALGORITHM,"tool_sha256":{k:pilot.tool_sha(v) for k,v in tools.items()},"receipt_schema_sha256":pilot.text_sha(ROOT/"tools/ai/ab_campaign_receipt.schema.json"),"binary_sha256":{"bin/OpenRA.exe":"5693f355792ebb68699793f96ef2167b733c5e7756f580858c5090226418c984","bin/OpenRA.dll":"92ee9dacd08869593dc5ad70c2d1ce48f701caf8277ea3bd692acf2224a8ca77","bin/OpenRA.Mods.Cameo.dll":"41f37982c146f73b4a9c07071f34b47e214178cb9413e514f05af9af2d44b3a4"},"round_stages":pilot.ROUND_STAGES,"acceptance_thresholds":pilot.DEFAULT_THRESHOLDS,"slot_policy":dict(pilot.SLOT_POLICY),"seeds":[1337,7331],"maps":[{"name":k,"path":v[0],"sha256":v[1],"required_seats":v[2]} for k,v in pilot.MAPS.items()],"setups":[{"id":n,"team_size":s,"map":m,"team_factions":list(f)} for n,s,m,f in pilot.SETUPS]}

class PilotPlanTests(unittest.TestCase):
 def test_approved_amendment_expands_to_64_side_swapped_games(self):
  m=manifest();self.assertTrue(pilot.validate(m,ROOT)); jobs=pilot.make_jobs(m)
  self.assertEqual(16,len(pilot.SETUPS));self.assertEqual(64,len(jobs))
  self.assertEqual(32,len({j["cell_id"].rsplit("|",1)[0] for j in jobs}))
  for i in range(0,len(jobs),2): pass
  for setup, *_ in pilot.SETUPS:
   pair=[j for j in jobs if j["setup"]==setup and j["seed"]==1337]
   self.assertEqual({0,1},{j["game_in_pair"] for j in pair})
   self.assertEqual({("A","B"), ("B","A")},{(j["control_side"],j["treatment_side"]) for j in pair})
   # Each arm plays each spawn set once: control's spawns in game 0 are treatment's in game 1. (The old check here,
   # "the spawn lists differ", passed on list ORDER while control held the same spawns in both games.)
   spawns=lambda job,arm:{x["spawn"] for x in job["seat_assignments"] if x["arm"]==arm}
   g0,g1=sorted(pair,key=lambda j:j["game_in_pair"])
   self.assertEqual(spawns(g0,"control"),spawns(g1,"treatment"))
   self.assertEqual(spawns(g0,"treatment"),spawns(g1,"control"))
   self.assertFalse(spawns(g0,"control")&spawns(g1,"control"))
  result=pilot.dry_run(m,ROOT)
  self.assertEqual(0,result["launches"]);self.assertFalse(result["execution_authorized"])
  self.assertEqual(11.07,result["worker_hours_estimate_at_8_5m_each"])
  self.assertEqual(8.23,result["parallel_slot_wall_estimate_hours_at_8_5m_each"])
  self.assertEqual([5.67,10.8],result["parallel_slot_wall_estimate_range_hours_5_to_12m_each"])

 def test_generated_map_writer_proves_mixed_faction_4v4_seats_without_launch(self):
  m=manifest();job=next(j for j in pilot.make_jobs(m) if j["team_size"]==4 and j["game_in_pair"]==1)
  with tempfile.TemporaryDirectory() as temp:
   dest=pathlib.Path(temp)/"variant";proof=pilot.prove_generated_map(job,ROOT,dest)
   monitor_text=(dest/"ab_campaign_monitor.lua").read_text(encoding="utf-8")
  self.assertEqual("generated_map.yaml",proof["seat_proof_source"])
  self.assertEqual(8,len(proof["seats"]))
  self.assertEqual({"td_gdi","td_nod","ra1_allies","ra1_soviets"},{x["faction"] for x in proof["seats"]})
  self.assertTrue(all(x["home_location"] for x in proof["seats"]))
  self.assertEqual(45000,proof["runtime_monitor"]["cap_tick"])
  self.assertEqual("AB_CAMPAIGN_ACTOR_SAMPLE",proof["runtime_monitor"]["actor_count_marker"])
  self.assertIn('"Neutral", "Creeps"',monitor_text)
  self.assertIn('AB_CAMPAIGN_CAP tick=',monitor_text)

 def test_campaign_monitor_preserves_early_conquest_end(self):
  # A required "cap" objective permanently blocks the survivor's win: MissionObjectives.MarkCompleted
  # only fires OnPlayerWon when every required objective is Completed. The monitor must therefore not
  # add any objective; at cap it fails each campaign seat's existing primary (conquest) objective.
  with tempfile.TemporaryDirectory() as temp:
   dest=pathlib.Path(temp)
   (dest/"duel_rules.yaml").write_text("World:\n\tMapOptions:\n",encoding="utf-8")
   pilot.install_campaign_monitor(dest,2,cap_tick=1000,sample_interval=500)
   monitor=(dest/"ab_campaign_monitor.lua").read_text(encoding="utf-8")
  self.assertNotIn("AddPrimaryObjective",monitor)
  self.assertNotIn("AddSecondaryObjective",monitor)
  self.assertIn("CampaignSeatNames",monitor)
  self.assertIn("GetObjectiveType",monitor)
  self.assertIn("MarkFailedObjective",monitor)
  self.assertIn("AB_CAMPAIGN_CAP tick=",monitor)

 def test_map_tamper_and_execution_authority_fail_closed(self):
  m=manifest();m["maps"][0]["sha256"]="0"*64
  with self.assertRaisesRegex(ValueError,"map path/SHA"):
   pilot.validate(m,ROOT)
  m=manifest();m["execution_approved"]=True
  with self.assertRaisesRegex(ValueError,"must not authorize"):
   pilot.validate(m,ROOT)
  m=manifest();m["slot_policy"]["max_parallel_small_games"]=4
  with self.assertRaisesRegex(ValueError,"slot/memory policy"):
   pilot.validate(m,ROOT)

 def test_arm_materialization_isolated_and_matches_pinned_payload(self):
  with tempfile.TemporaryDirectory() as temp:
   base=pathlib.Path(temp)
   control=pilot.materialize_ai_arm(ROOT,base/"control")
   treatment=pilot.materialize_ai_arm(ROOT,base/"treatment",pilot.SWITCH)
   self.assertEqual(pilot.ai_payload_sha(ROOT),control["payload_sha256"])
   self.assertEqual(pilot.ai_payload_sha(ROOT,pilot.SWITCH),treatment["payload_sha256"])
   self.assertGreater(treatment["changed_fields"],0)
   self.assertTrue(treatment["changed_files"])
   self.assertFalse(treatment["runnable"])
   self.assertEqual(["ai"], [p.name for p in (base/"treatment"/"mods"/"cameo").iterdir()])
   with self.assertRaisesRegex(ValueError,"destination must be new"):
    pilot.materialize_ai_arm(ROOT,base/"treatment",pilot.SWITCH)

 def test_dual_arm_ai_aliases_isolate_selected_switch(self):
  with tempfile.TemporaryDirectory() as temp:
   result=pilot.materialize_dual_arm_ai(ROOT,pathlib.Path(temp)/"combined",pilot.SWITCH)
   text=(pathlib.Path(temp)/"combined"/"mods"/"cameo"/"ai"/"ai.yaml").read_text(encoding="utf-8")
   self.assertEqual({"control":"hard_control","treatment":"hard_treatment"},result["arm_types"])
   self.assertIn("Bots: easiest, veryeasy, easy, medium, hard, veryhard, brutal, challenger, unbeatable, cameogod, hard_control, hard_treatment",text)
   self.assertIn("Condition: campaign_treatment\n\t\tBots: hard_treatment",text)
   # The harvester traits carry other keys/comments (UBA-HARV-01, HARV-CAP-01) between the header and the
   # condition, so assert on each trait's own block rather than on adjacent lines.
   def trait_block(header):
    start=text.index("\n\t"+header+":\n")+1
    end=text.find("\n\t",start)
    while end!=-1 and text[end+2:end+3] in ("\t","#"):end=text.find("\n\t",end+1)
    return text[start:end]
   generic=trait_block("HarvesterBotModuleCA@generic")
   self.assertIn("\t\tRequiresCondition: genericbot && !campaign_treatment\n",generic)
   self.assertNotIn("UseHarvesterLogistics",generic)
   arm=trait_block("HarvesterBotModuleCA@campaign_treatment")
   self.assertTrue(arm.startswith("\tHarvesterBotModuleCA@campaign_treatment:\n\t\tUseHarvesterLogistics: true\n"))
   self.assertIn("\t\tRequiresCondition: campaign_treatment\n",arm)
   self.assertIn("UseHarvesterLogistics: true",text)

 def test_text_pins_ignore_checkout_line_endings(self):
  # A Windows checkout (CRLF .py/.json) and a Linux one (LF) must pin the same tool hash;
  # binary pins (map packages, engine) keep byte hashes.
  with tempfile.TemporaryDirectory() as d:
   lf=pathlib.Path(d)/"lf.py";crlf=pathlib.Path(d)/"crlf.py"
   lf.write_bytes(b"a = 1\nb = 2\n");crlf.write_bytes(b"a = 1\r\nb = 2\r\n")
   self.assertEqual(pilot.text_sha(lf),pilot.text_sha(crlf))
   self.assertNotEqual(pilot.sha(lf),pilot.sha(crlf))
 def test_missing_map_is_rejected(self):
  m=manifest();m["maps"][0]["path"]="mods/cameo/maps/missing.oramap"
  with self.assertRaisesRegex(ValueError,"map path/SHA"):
   pilot.validate(m,ROOT)

 def test_adjudicator_keeps_cap_unknown_and_sums_team_economy(self):
  m=manifest(); job=next(j for j in pilot.make_jobs(m) if j["team_size"]==2 and j["game_in_pair"]==0)
  seats=[dict(s) for s in job["seat_assignments"]]; rows=[]
  for seat in seats:
   outcome="won" if seat["side"]==job["treatment_side"] else "lost"
   rows.append({"player":{"home":seat["home"],"bot_type":seat["bot_type"],"faction":seat["faction"],"outcome":outcome},"stats_timeline":[{"tick":100,"earned":12,"spent":5,"banked":7}]})
  receipt={"cell_id":job["cell_id"],"manifest_sha256":"a"*64,"switch":job["switch"],"setup":job["setup"],"map":job["map"],"map_sha256":job["map_sha256"],"seed":job["seed"],"pair":job["pair"],"game_in_pair":job["game_in_pair"],"control_side":job["control_side"],"treatment_side":job["treatment_side"],"arm_bot_types":job["arm_bot_types"],"status":"NATURAL_END","end_reason":"natural","seat_proof_source":"generated_map.yaml","map_yaml_sha256":"b"*64,"seats":seats}
  got=pilot.adjudicate(rows,receipt,job,"a"*64)
  self.assertEqual("TREATMENT_WIN",got["verdict"]);self.assertEqual(24,got["team_totals"]["control"]["earned"])
  receipt.update({"status":"CENSORED_CAP","cap_marker":True,"cap_tick":45000,"support_complete":True})
  censored=pilot.adjudicate(rows,receipt,job,"a"*64)
  self.assertEqual("CENSORED_CAP",censored["verdict"]);self.assertEqual(24,censored["team_totals"]["treatment"]["earned"])
  receipt["cap_tick"]=15000
  self.assertEqual("INVALID_UNKNOWN",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])
  # the Lua cap marker lands on the first tick AT/AFTER the cap (observed
  # 45001 for cap 45000; A5 receipts showed 16001 for cap 16000) — accept it
  receipt["cap_tick"]=45001
  self.assertEqual("CENSORED_CAP",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])
  receipt["cap_tick"]=45002
  self.assertEqual("INVALID_UNKNOWN",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])
  receipt["cap_tick"]=45000;receipt["seats"][0]["spawn"]+=1
  self.assertEqual("INVALID_UNKNOWN",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])

 def test_adjudicator_joins_real_coordinate_home_records(self):
  # Real cameo-ai-matches.jsonl rows carry player.home as the SPAWN COORDINATE
  # ("22,16"), not the PlayerReference name ("Multi0"). Seats resolved by
  # prove_generated_map carry the coordinate in home_location. Joining on
  # seat["home"] silently INVALIDs every real record (DEFECT_2026-10-11).
  m=manifest(); job=next(j for j in pilot.make_jobs(m) if j["team_size"]==1 and j["game_in_pair"]==0)
  loc={"Multi0":"22,16","Multi1":"49,55"}
  seats=[dict(s,home_location=loc[s["home"]]) for s in job["seat_assignments"]]
  rows=[]
  for seat in seats:
   outcome="won" if seat["side"]==job["treatment_side"] else "lost"
   rows.append({"player":{"seat":"seat_3" if seat["home"]=="Multi0" else "seat_4","home":seat["home_location"],"spawn":0,"bot_type":seat["bot_type"],"faction":seat["faction"],"outcome":outcome},"stats":{"stats_timeline_fields":"tick,earned,spent,banked","stats_timeline":[[45000,90,40,50]]}})
  receipt={"cell_id":job["cell_id"],"manifest_sha256":"a"*64,"switch":job["switch"],"setup":job["setup"],"map":job["map"],"map_sha256":job["map_sha256"],"seed":job["seed"],"pair":job["pair"],"game_in_pair":job["game_in_pair"],"control_side":job["control_side"],"treatment_side":job["treatment_side"],"arm_bot_types":job["arm_bot_types"],"status":"NATURAL_END","end_reason":"natural","seat_proof_source":"generated_map.yaml","map_yaml_sha256":"b"*64,"seats":seats}
  got=pilot.adjudicate(rows,receipt,job,"a"*64)
  self.assertEqual("TREATMENT_WIN",got["verdict"],got.get("reason"))
  self.assertEqual(90,got["team_totals"]["treatment"]["earned"])
  # a wrong-shape home (neither coordinate nor name) stays fail-closed
  rows[0]["player"]["home"]="not,a,seat"
  self.assertEqual("INVALID_UNKNOWN",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])

 def test_adjudicator_rejects_allzero_economy_degenerate_cell(self):
  # When the overlay mod fails registration the engine rejects the arm bot
  # types; seats still produce records (declared bot_type persists) but every
  # timeline stays at zero earned/spent — such a cell must not be scored as a
  # cap-censored or natural game (DEFECT overlay registration, 2026-10-11).
  m=manifest(); job=next(j for j in pilot.make_jobs(m) if j["team_size"]==1 and j["game_in_pair"]==0)
  loc={"Multi0":"22,16","Multi1":"49,55"}
  seats=[dict(s,home_location=loc[s["home"]]) for s in job["seat_assignments"]]
  rows=[]
  for seat in seats:
   outcome="lost" if seat["side"]==job["control_side"] else "undecided"
   rows.append({"player":{"home":seat["home_location"],"bot_type":seat["bot_type"],"faction":seat["faction"],"outcome":outcome},"stats":{"stats_timeline_fields":"tick,earned,spent,banked","stats_timeline":[[750,0,0,6630],[45000,0,0,6630]]}})
  receipt={"cell_id":job["cell_id"],"manifest_sha256":"a"*64,"switch":job["switch"],"setup":job["setup"],"map":job["map"],"map_sha256":job["map_sha256"],"seed":job["seed"],"pair":job["pair"],"game_in_pair":job["game_in_pair"],"control_side":job["control_side"],"treatment_side":job["treatment_side"],"arm_bot_types":job["arm_bot_types"],"status":"CENSORED_CAP","end_reason":"cap","cap_marker":True,"cap_tick":45000,"support_complete":True,"seat_proof_source":"generated_map.yaml","map_yaml_sha256":"b"*64,"seats":seats}
  self.assertEqual("DEGENERATE_NO_ECONOMY",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])
  # a single active seat is enough: mixed flat/non-flat rows are not degenerate
  rows[1]["stats"]["stats_timeline"]=[[45000,90,40,50]]
  self.assertNotEqual("DEGENERATE_NO_ECONOMY",pilot.adjudicate(rows,receipt,job,"a"*64)["verdict"])

 def test_analyzer_preserves_all_unrun_planned_games(self):
  result=pilot.analyze(manifest(),"a"*64,[],[])
  self.assertEqual(64,len(result["games"]))
  self.assertEqual(16,len(result["setups"]))
  self.assertTrue(all(x["verdict"]=="INCOMPLETE_UNKNOWN" for x in result["games"]))
  self.assertTrue(all(x["paired_win_effect"] is None and x["paired_bootstrap_95ci"] is None for x in result["setups"]))


 def test_analyzer_pairs_only_natural_games_and_reports_interval_metrics(self):
  m=manifest(); jobs=[j for j in pilot.make_jobs(m) if j["setup"]==pilot.SETUPS[0][0]]
  receipts=[]; rows=[]
  for job in jobs:
   uid="g-"+job["cell_id"]
   treatment_wins=(job["pair"]==0)
   receipts.append({"cell_id":job["cell_id"],"game_uid":uid,"manifest_sha256":"a"*64,"switch":job["switch"],"setup":job["setup"],"map":job["map"],"map_sha256":job["map_sha256"],"seed":job["seed"],"pair":job["pair"],"game_in_pair":job["game_in_pair"],"control_side":job["control_side"],"treatment_side":job["treatment_side"],"arm_bot_types":job["arm_bot_types"],"status":"NATURAL_END","end_reason":"natural","seat_proof_source":"generated_map.yaml","map_yaml_sha256":"b"*64,"seats":job["seat_assignments"]})
   for seat in job["seat_assignments"]:
    won=(seat["side"]==job["treatment_side"])==treatment_wins
    rows.append({"game_uid":uid,"player":{"home":seat["home"],"bot_type":seat["bot_type"],"faction":seat["faction"],"outcome":"won" if won else "lost"},"stats":{"stats_timeline_fields":"tick,earned,spent,banked","stats_timeline":[[5000,10,4,6],[45000,90,40,50]]},"campaign_events":[{"kind":"refinery_placed","tick":7000}]})
  result=pilot.analyze(m,"a"*64,receipts,rows)
  setup=next(x for x in result["setups"] if x["setup"]==jobs[0]["setup"])
  self.assertEqual(2,setup["complete_natural_pairs"])
  self.assertEqual([1.0,-1.0],setup["paired_win_differences"])
  self.assertEqual(0.0,setup["paired_win_effect"])
  self.assertEqual(4,setup["fixed_interval_team_economy"]["treatment"]["5000"]["seat_samples"])
  self.assertEqual(4,setup["campaign_event_metrics"]["treatment"]["counts"]["refinery_placed"])

 def test_ratchet_acceptance_regression_and_slot_rules(self):
  self.assertEqual({"control_groups":["BU_harvester_logistics"],"treatment_groups":["BU_harvester_logistics","U_ut4_expansion_appetite"]},pilot.treatment_baseline(["BU_harvester_logistics"],"U_ut4_expansion_appetite"))
  self.assertEqual("ACCEPT",pilot.acceptance_decision(rounds=16,treatment_wins=12,control_wins=4,economy_not_worse=True,economy_better=False,army_not_worse=True))
  self.assertEqual("CONTINUE",pilot.acceptance_decision(rounds=32,treatment_wins=20,control_wins=12,economy_not_worse=True,economy_better=False,army_not_worse=True))
  self.assertEqual("PARK",pilot.acceptance_decision(rounds=64,treatment_wins=32,control_wins=32,economy_not_worse=True,economy_better=False,army_not_worse=True))
  self.assertEqual("ACCEPT",pilot.acceptance_decision(rounds=64,treatment_wins=32,control_wins=32,economy_not_worse=True,economy_better=True,army_not_worse=True,earned_spent_delta=.01,army_efficiency_delta=.02,kill_exchange_delta=.01))
  self.assertEqual("CONTINUE",pilot.acceptance_decision(rounds=16,treatment_wins=10,control_wins=6,economy_not_worse=False,economy_better=False,army_not_worse=False))
  with self.assertRaisesRegex(ValueError,"fix/safety"):
   pilot.treatment_baseline([],"AG_assault_fanout")
  self.assertTrue(pilot.regression_due(5));self.assertFalse(pilot.regression_due(4))
  c=pilot.SlotCounter(); floor=24*1024**3
  # At most TWO parallel small games (a second needs >=14 GiB free).
  self.assertTrue(c.acquire("a",1,floor));self.assertTrue(c.acquire("b",2,floor));self.assertFalse(c.acquire("c",1,floor));self.assertFalse(c.acquire("d",2,floor))
  self.assertFalse(c.acquire("large",4,floor));c.release("a");c.release("b");c.release("c")
  self.assertTrue(c.acquire("large",4,floor));self.assertFalse(c.acquire("small",1,floor));
  with self.assertRaises(ValueError): c.update_private_bytes("large",11*1024**3)
  # Single game admits at the measured-peak+3 GiB floor; a second small game needs the 14 GiB parallel floor.
  self.assertFalse(pilot.slots_available(1,pilot.RAM_FLOOR_BYTES-1))
  self.assertTrue(pilot.slots_available(1,pilot.RAM_FLOOR_BYTES))
  self.assertFalse(pilot.slots_available(1,pilot.PARALLEL_RAM_FLOOR_BYTES-1,active_slots=1,active_team_sizes=(1,)))
  self.assertTrue(pilot.slots_available(1,pilot.PARALLEL_RAM_FLOOR_BYTES,active_slots=1,active_team_sizes=(1,)))
  with tempfile.TemporaryDirectory() as temp:
   db1=pilot.SqliteSlotCounter(pathlib.Path(temp)/"slots.sqlite")
   db2=pilot.SqliteSlotCounter(pathlib.Path(temp)/"slots.sqlite")
   self.assertTrue(db1.acquire("x",1,floor));self.assertTrue(db2.acquire("y",2,floor))
   self.assertFalse(db1.acquire("z",1,floor));self.assertFalse(db2.acquire("fourth",1,floor))
   self.assertFalse(db2.acquire("exclusive",4,floor));db2.heartbeat("x",1024);db1.release("x");db2.release("y");db1.release("z")
   self.assertTrue(db2.acquire("exclusive",4,floor));self.assertFalse(db1.acquire("small",1,floor))
   with self.assertRaisesRegex(ValueError,"memory cap"): db2.heartbeat("exclusive",11*1024**3)
   db2.release("exclusive");db2.release("y");db1.release("z")

if __name__=="__main__": unittest.main()
