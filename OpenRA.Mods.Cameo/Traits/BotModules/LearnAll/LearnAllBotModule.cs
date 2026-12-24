#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The knob names a learned estimate is stored under. One name = one owner (the consumer that reads it).</summary>
	public static class LearnAllKnobs
	{
		/// <summary>The wave-mix role value (ARMY-MIX-01): how much a missing role is worth in the current match-up. Read through IBotMixLearning.TryRoleValues.</summary>
		public static string WaveRole(string role) => "wave_role." + role;

		/// <summary>TECH-CONTEST-01 S4c: the escort speed floor (registry row tech_contest.escort_speed_floor, rank 100). Owner TechContestRules; the value is the same name, so there is one owner.</summary>
		public const string TechEscortSpeedFloor = TechContestRules.EscortSpeedFloorKnob;
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("LEARN-ALL-02 P1b: the release-side reader of the accepted learned snapshot (LearnedFile). It provides IBotMixLearning from the four learned axes",
		"(global, own faction, enemy faction, observed style) of the bot's own personality, falling back to the global table, and reads the file once at match start.",
		"It never fits, never writes and never changes a decision on its own: a role it does not know is neutral. Off (the default) = no provider = the classic path.")]
	public class LearnAllBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Mod-relative path of the accepted snapshot written by tools/ai/fit_learn_all.py. A bare path resolves inside the cameo package; 'package|path' is honoured.")]
		public readonly string LearnedFile = "ai/learned/learn_all.yaml";

		[Desc("Ticks between refreshes of the enemy faction list (player-level information only).")]
		public readonly int RefreshTicks = 250;

		[Desc("DEV only: blend the accepted estimate with supported council experts when their snapshot export matches.")]
		public readonly bool LearnCouncilActive = false;

		public override object Create(ActorInitializer init) { return new LearnAllBotModule(init.Self, this); }
	}

	public partial class LearnAllBotModule : ConditionalTrait<LearnAllBotModuleInfo>, IBotMixLearning, IBotLearnedKnobs, IBotFlooredKnobs
	{
		readonly World world;
		readonly OpenRA.Player player;
		IBotCurrentPersonality[] personalityProviders;
		IBotObservedMainTargetStyle[] styleProviders;
		IBotMainTargetProvider[] mainTargetProviders;
		string lastMainTarget = "";
		string lastMainStyle;
		// The accepted snapshot, read once in Created (world load, before the game shows as ready) and held in memory: no decision, refresh or seat read opens a file during play.
		// An empty table (the initial value) is the neutral answer, so a module that never ran Created also decides nothing.
		LearnTable table = new();
		string[] enemies = Array.Empty<string>();
		string ownFaction = "";
		int refreshedAt = int.MinValue;
		AblationLatch ablateLearnAll;

		public LearnAllBotModule(Actor self, LearnAllBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		// The one place the snapshot file is opened (user rule: one-time work at load, no I/O after tick 10). The trait is created with the player actor, before any condition
		// is granted, so the table is loaded whether or not the module is enabled later; a disabled module simply never reads it.
		protected override void Created(Actor self)
		{
			base.Created(self);
			table = Load();
		}

		bool IBotMixLearning.TryRoleValues(string role, out MixRoleValues values)
		{
			values = default;
			if (IsTraitDisabled || role == null || ablateLearnAll.Off(player, AblationIds.LearnAll))
				return false;

			Refresh();
			var personality = Personality();
			var axes = table.Find(personality, LearnAllKnobs.WaveRole(role));
			if (axes == null)
				return false;

			var (mainTarget, mainStyle) = ReadMainTarget();
			var enemyEff = axes.EnemyEff(enemies, mainTarget);

			// S_obs: the observed style of the main target owner when a classifier provides one and the table has learned it; unseen, unknown or no provider = 0 = the exact
			// three-axis result (null never fabricates a style, and nothing here reads an enemy's personality or true label).
			var styleValue = mainStyle != null && axes.Style.TryGetValue(mainStyle, out var learnedStyle) ? learnedStyle / 1000.0 : 0.0;
			values = new MixRoleValues(axes.Global / 1000.0, axes.Own(ownFaction) / 1000.0, enemyEff / 1000.0, styleValue);
			return true;
		}

		/// <summary>
		/// The generic read seam (IBotLearnedKnobs): the decision value of any stored knob in this match-up, in per-mille. False when the module is off or ablated, the knob is empty or
		/// not in the snapshot: the consumer then uses its prior. The unseen observed style (B4) resolves as the exact three-axis result.
		/// </summary>
		bool IBotLearnedKnobs.TryResolvePermille(string knob, out int permille)
		{
			var held = ReadFactorOnce(knob, out permille, out var enabled);
			if (enabled)
				NoteKnobRead(knob, held, permille);
			return held;
		}

		int IBotFlooredKnobs.ResolveFloored(string knob, int prior, int min, int max, int floor, out int learned)
		{
			var held = ReadFactorOnce(knob, out var permille, out var enabled);
			var scaled = held ? ((long)prior * Math.Max(0, permille) + 500) / 1000 : prior;
			learned = (int)Math.Clamp(scaled, min, max);
			var used = DefendHitCA.Used(learned, floor);
#if CAMEO_DEV_LOGGING
			if (enabled && used == learned)
			{
				NoteKnobRead(knob, held, permille);
				RecordResolved(knob, prior, min, max, learned, learned != scaled, 0);
			}
#endif
			return used;
		}

		bool ReadFactorOnce(string knob, out int permille, out bool enabled)
		{
			permille = LearnAllMath.One;
			enabled = false;
			if (IsTraitDisabled || string.IsNullOrEmpty(knob) || ablateLearnAll.Off(player, AblationIds.LearnAll))
				return false;

			Refresh();
			var personality = Personality();
			var (mainTarget, mainStyle) = ReadMainTarget();
			var held = TryResolve(table, personality, knob, ownFaction, enemies, mainTarget, mainStyle, out permille);
#if CAMEO_DEV_LOGGING
			if (Info.LearnCouncilActive)
				ReadCouncil(personality, knob, mainTarget, mainStyle, held, ref permille);
#endif
			enabled = true;
			return held;
		}

		// The role consumer caches only resolved weights. The shared reader owns the context and its refresh cadence.
		internal bool TryGetBuildRoleContext(out BuildRoleReadContext context)
		{
			context = default;
			if (IsTraitDisabled || ablateLearnAll.Off(player, AblationIds.LearnAll))
				return false;

			Refresh();
			var (faction, style) = ReadMainTarget(out var target);
			context = new BuildRoleReadContext(refreshedAt, Personality(), target, faction, style);
			return true;
		}

		// L3 read proof: implemented only in LearnAllBotModule.ReadProofDev.cs (CAMEO_DEV_LOGGING). Without it the compiler removes the call, so a release build records nothing.
		partial void NoteKnobRead(string knob, bool inTable, int permille);

		/// <summary>
		/// The seat's learning context for the DEV exposure writer: own faction, one faction per enemy PLAYER of the assigned stance, the authoritative main target and its observed style, and the
		/// current personality. A bot is named by the faction it got, anyone else by the public name; no decision reads this. Works whether or not the module is enabled (training is independent
		/// of the read switch). The main target is the LAST one seen while it was still playing; "" = never had one. Never an enemy's personality.
		/// </summary>
		public LearnSeatContext SeatContext()
		{
			// Called by the DEV writer at game over only. It reads no decision cache: every enemy is decided by then and the decision list is empty.
			ObserveMainTarget();
			return new LearnSeatContext(OwnFactionOf(player), StanceEnemyFactionsOf(world.Players, player, RecordFactionOf), lastMainTarget, lastMainStyle, Personality());
		}

		/// <summary>
		/// Record-only look at the authoritative main target and its observed style for the DEV writer's tick. It reads the live providers through ReadMainTarget (the same read the decision
		/// path makes, which caches nothing) and touches NONE of the decision-path state (no refresh phase, no cached faction or enemies), so a game with the writer on decides exactly as one with it off.
		/// </summary>
		public void ObserveMainTarget()
		{
			var (_, style) = ReadMainTarget();
			var target = mainTargetProviders.Select(p => p.MainTarget).FirstOrDefault(t => t != null);

			// Only a target that is still playing is taken. A decided one has no observed style any more, so taking it would erase the game's reading at game over.
			if (target == null || target.WinState != WinState.Undefined)
				return;

			var faction = RecordFactionOf(target);
			if (faction.Length == 0)
				return;

			lastMainTarget = faction;
			lastMainStyle = style;
		}

		(string Faction, string Style) ReadMainTarget() => ReadMainTarget(out _);

		(string Faction, string Style) ReadMainTarget(out OpenRA.Player target)
		{
			mainTargetProviders ??= player.PlayerActor.TraitsImplementing<IBotMainTargetProvider>().ToArray();
			styleProviders ??= player.PlayerActor.TraitsImplementing<IBotObservedMainTargetStyle>().ToArray();
			var styleProvider = styleProviders.FirstEnabledTraitOrDefault();
			return MainTargetContext(mainTargetProviders, BotFactionView.PublicFactionOf, styleProvider, out target);
		}

		internal static (string Faction, string Style) MainTargetContext(IBotMainTargetProvider[] providers,
			Func<OpenRA.Player, string> publicFaction, IBotObservedMainTargetStyle styleProvider) =>
			MainTargetContext(providers, publicFaction, styleProvider, out _);

		static (string Faction, string Style) MainTargetContext(IBotMainTargetProvider[] providers,
			Func<OpenRA.Player, string> publicFaction, IBotObservedMainTargetStyle styleProvider, out OpenRA.Player read)
		{
			foreach (var provider in providers)
				if (provider.MainTarget is OpenRA.Player target)
				{
					read = target;
					return (publicFaction(target) ?? "", styleProvider?.ObservedStyleOf(target));
				}

			read = null;
			return ("", null);
		}

		// The providers are resolved once (the player actor's traits never change): the reads run per knob per decision, so no enumeration allocates per call (Workhorse F3).
		string Personality() => (personalityProviders ??= player.PlayerActor.TraitsImplementing<IBotCurrentPersonality>().ToArray()).FirstEnabledTraitOrDefault()?.CurrentPersonality;

		/// <summary>The pure half of the read seam: false for an empty table argument or a knob the table does not hold, else exactly LearnTable.Resolve (style unseen).</summary>
		public static bool TryResolve(LearnTable learned, string personality, string knob, string ownFaction, IReadOnlyList<string> enemyFactions, string mainTargetFaction, out int permille) =>
			TryResolve(learned, personality, knob, ownFaction, enemyFactions, mainTargetFaction, null, out permille);

		/// <summary>The same with the observed-style bucket of the main target owner: null or a bucket the table never learned = unseen = the exact three-axis result.</summary>
		public static bool TryResolve(LearnTable learned, string personality, string knob, string ownFaction, IReadOnlyList<string> enemyFactions, string mainTargetFaction, string observedStyle, out int permille)
		{
			permille = LearnAllMath.One;
			if (learned == null || string.IsNullOrEmpty(knob) || learned.Find(personality, knob) == null)
				return false;

			permille = learned.Resolve(personality, knob, ownFaction, enemyFactions, mainTargetFaction, observedStyle);
			return true;
		}

		LearnTable Load()
		{
			// Fail closed (LearnAllLoader): path resolution, the existence check, the open and the parse all run inside the loader's guard, because Created runs for every player actor whether or not
			// the module is on, so no failure here may abort the world load. A missing file = empty table, status "missing"; any failure = empty table, status "error".
			LearnLoadResult Shipped() => LearnAllLoader.Load(
				() => LearnedFilePath.Resolve(Info.LearnedFile),
				path => Game.ModData.DefaultFileSystem.Exists(path),
				path => Game.ModData.DefaultFileSystem.Open(path),
				Info.LearnedFile);
#if CAMEO_DEV_LOGGING
			var result = WorldTable(Shipped);
#else
			var result = Shipped();
#endif
			PolicyHash = result.PolicyHash;
			LoadStatus = result.Status;
#if CAMEO_DEV_LOGGING
			SnapshotSha256 = result.SnapshotSha256;
#endif
			return result.Table;
		}

		/// <summary>How the snapshot load at Created ended: "loaded", "missing" (no file, empty table) or "error" (open or parse failed, empty table); "" before Created.</summary>
		public string LoadStatus { get; private set; } = "";

		/// <summary>CP113: SHA-256 (lower-case hex, line endings normalised) of the snapshot bytes this module loaded; "" when the file is missing, damaged or not yet loaded.
		/// Compare a saved value with <see cref="LearnAllPolicy.ComparePolicy"/> when a game is resumed. Read-only; it never changes a decision.</summary>
		public string PolicyHash { get; private set; } = "";
#if CAMEO_DEV_LOGGING
		public string SnapshotSha256 { get; private set; }
#endif

		// Player-level information only: the lobby (public) factions of the enemy players and of the main target, never actors.
		void Refresh()
		{
			var tick = world.WorldTick;
			if (refreshedAt != int.MinValue && tick - refreshedAt < Math.Max(1, Info.RefreshTicks))
				return;

			refreshedAt = tick;
			ownFaction = OwnFactionOf(player);
			enemies = EnemyFactionsOf(world, player);
		}

		// The one owner of the seat's faction context: the decision cache (Refresh) and the DEV read proof both use it, so they can never disagree.
		static string OwnFactionOf(OpenRA.Player player) => player.Faction?.InternalName ?? "";

		static string[] EnemyFactionsOf(World world, OpenRA.Player player) => world.Players
			.Where(p => p != player && !p.NonCombatant && !p.Spectating && player.RelationshipWith(p) == PlayerRelationship.Enemy)
			.Select(BotFactionView.PublicFactionOf)
			.ToArray();

		// Record path. The assigned stance mask, not RelationshipWith: a decided player is Spectating and reads as an ally, so at game over the decision list above is empty,
		// and a player defeated early drops out of it.
		internal static string[] StanceEnemyFactionsOf(IEnumerable<OpenRA.Player> players, OpenRA.Player player, Func<OpenRA.Player, string> faction) => players
			.Where(p => p != player && !p.NonCombatant && player.EnemyPlayersMask.Overlaps(p.PlayerMask))
			.Select(faction)
			.ToArray();

		// A record names the faction a bot really got: a lobby pick that is not public reads "" and would train no enemy-faction scope. A human keeps the public name.
		internal static string RecordFactionOf(OpenRA.Player other) => other.IsBot ? OwnFactionOf(other) : BotFactionView.PublicFactionOf(other);
	}
}


namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The player-level context of one bot seat that a learning exposure record carries. Factions are public names ("" = hidden or unpicked); no actor, no enemy personality.</summary>
	public readonly struct LearnSeatContext
	{
		public readonly string OwnFaction;
		public readonly IReadOnlyList<string> Enemies;
		public readonly string MainTarget;
		public readonly string MainTargetStyle;
		public readonly string Personality;

		public LearnSeatContext(string ownFaction, IReadOnlyList<string> enemies, string mainTarget, string mainTargetStyle, string personality)
		{
			OwnFaction = ownFaction;
			Enemies = enemies;
			MainTarget = mainTarget;
			MainTargetStyle = mainTargetStyle;
			Personality = personality;
		}
	}
}
