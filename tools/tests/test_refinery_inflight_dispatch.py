"""Source contracts for the interval between placement dispatch and host execution."""
from pathlib import Path

MODULE = Path(__file__).resolve().parents[2] / "OpenRA.Mods.CA/Traits/BotModules"
LOGIC = MODULE / "BotModuleLogic"


def test_dispatch_paths_respect_pending_item():
    for suffix, item in [("", "currentBuilding"), (".PerfBbLaneB", "search.Item"),
                         (".PerfBbLaneC", "entry.Item")]:
        code = (LOGIC / f"BaseBuilderQueueManagerCA{suffix}.cs").read_text(encoding="utf8")
        guard = f"baseBuilder.RefPlacementMarkLive({item})"
        assert (f"!{guard} && !baseBuilder.RefinerySearchOwns({item})" if suffix else
                f"if ({guard} || baseBuilder.RefinerySearchOwns({item}))") in code
    search = (LOGIC / "RefinerySiteSearch.cs").read_text(encoding="utf8")
    assert "byItem.ContainsKey(item) || baseBuilder.RefPlacementMarkLive(item)" in search


def test_both_dispatchers_mark_items_and_retry_is_bounded():
    code = (LOGIC / "BaseBuilderQueueManagerCA.cs").read_text(encoding="utf8")
    for item in ("currentBuilding", "item"):
        assert f"baseBuilder.NoteRefineryPlacementOrder({item});" in code
    builder = (MODULE / "BaseBuilderBotModuleCA.cs").read_text(encoding="utf8")
    assert "refPlacementMarks.TryGetValue(item, out var tick)" in builder
    assert "world.WorldTick - tick <= BotQueuePendingTerminal.MaxInFlightTicks" in builder
