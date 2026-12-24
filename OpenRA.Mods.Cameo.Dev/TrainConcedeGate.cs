// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
namespace OpenRA.Mods.Cameo.Traits
{
	internal static class TrainConcedeGate
	{
		internal static bool Allow(bool headless, bool host, bool fresh, int clients, bool inertReferee, int seats, bool human) =>
			headless && host && fresh && clients == 1 && inertReferee && seats >= 2 && !human;

		internal const string Reason = "team_no_yard_mcv_production_refinery_weaker";
		internal readonly record struct Request(int Tick, int Since);
		internal sealed record Detail(int seat, int team, int tick, int since, string reason);
		internal static Detail Describe(int index, int team, Request request) =>
			new(index, team, request.Tick, request.Since, Reason);

		internal static bool Record(bool lost, bool sent) => lost && sent;
		internal static bool Losing(long own, long enemy) => own >= 0 && enemy > own;

		internal static bool Held(int now, int since) => now - since >= 1500;
		internal static bool Due(int now, int since, bool alliesReady, bool viableEnemy) =>
			Held(now, since) && alliesReady && viableEnemy;
	}
}
#endif
