#if CAMEO_DEV_LOGGING
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Last observer state for the current capture escort, joined by its stable episode.</summary>
	public sealed class CaptureEscortDev
	{
		sealed class SeatTrace { public CaptureEscortDev Latest; }

		static readonly ConditionalWeakTable<Player, SeatTrace> States = new();

		public static CaptureEscortDev Latest(Player player) =>
			States.TryGetValue(player, out var seat) ? seat.Latest : null;

		public BotClaimEpisode Episode;
		public uint Target;
		public CPos TargetCell, Rally;
		public int SelectedTick, Expires, TimeoutTick, Draftable, Drafted, WalkBacks, NearValue, Defence, InitialDefence;
		public string Selection;
		public bool Ready, Thinned, TimedOut;

		public static CaptureEscortDev Start(Player player, BotClaimEpisode episode, uint target, CPos cell, int expires, int defence)
		{
			var trace = new CaptureEscortDev();
			States.GetValue(player, static _ => new SeatTrace()).Latest = trace;
			trace.Episode = episode;
			trace.Target = target;
			trace.TargetCell = cell;
			trace.Expires = expires;
			trace.SelectedTick = trace.TimeoutTick = -1;
			trace.Draftable = trace.Drafted = -1;
			trace.NearValue = -1;
			trace.WalkBacks = 0;
			trace.Defence = trace.InitialDefence = defence;
			trace.Selection = "unread";
			trace.Ready = trace.Thinned = trace.TimedOut = false;
			trace.Rally = default;
			return trace;
		}

		public static CaptureEscortDev Active(Player player, int tick) =>
			Latest(player) is { } trace && trace.Expires > tick ? trace : null;

		public void Select(int tick, string selection, CPos rally)
		{
			SelectedTick = tick;
			Selection = selection;
			Rally = rally;
			Draftable = Drafted = -1;
		}
	}
}
#endif
