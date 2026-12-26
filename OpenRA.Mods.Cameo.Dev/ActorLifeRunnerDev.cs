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

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("ACTOR-LIFE-01, DEV only. Named by the actor-life test map alone; no shipped rule file lists it.",
		"Takes every actor from the loaded rules (no typed list), creates it, lets it move and fight, damages it and ends it",
		"(kill, sell, deploy, loaded, capture), in small batches. Writes START and END per life, unbuffered, to",
		"<SupportDir>/Logs/actor_life_progress.log. Reads <SupportDir>/actor_life_control.txt (pass, tech, limit, skip, solo, group).",
		"It catches no exception: a crash must stay a crash.")]
	public sealed class ActorLifeRunnerDevInfo : TraitInfo
	{
		[Desc("Map player that owns the tested actor.")]
		public readonly string OwnerA = "SideA";

		[Desc("Map player that owns the targets and the capturer. Must be an enemy of OwnerA.")]
		public readonly string OwnerB = "SideB";

		[Desc("Lives that run at the same time.")]
		public readonly int Batch = 8;

		[Desc("Half the width and height, in cells, of what the window shows. A life placed outside is run again alone.")]
		public readonly int ViewHalfWidth = 24;

		[Desc("See ViewHalfWidth.")]
		public readonly int ViewHalfHeight = 13;

		public override object Create(ActorInitializer init) => new ActorLifeRunnerDev(this);
	}

	public sealed class ActorLifeRunnerDev : IWorldLoaded, ITick, INotifyActorDisposing
	{
		enum Ending { Kill, Sell, Deploy, Loaded, Capture, Bare }

		sealed class Life
		{
			public ActorInfo Info;
			public Ending Ending;
			public bool Solo;
			public bool Retry;
			public bool Group;
			public bool Harness;
			public bool Started;
			public bool Offscreen;
			public Actor Subject;
			public Actor Twin;
			public CPos Cell;
			public Armament[] Arms = [];
			public readonly List<Actor> Extras = [];
			public readonly SortedSet<string> Fired = new(StringComparer.Ordinal);
			public int DiedAt = -1;
			public int Loaded;
			public int Deploys;
			public bool Captured;
			public readonly HashSet<IIssueDeployOrder> Aimed = [];
			public string Key => Info.Name + " " + Ending.ToString().ToLowerInvariant();
		}

		// Deploy traits that open target picking, and the order by which the picked target then reaches them (trait class name -> order).
		static readonly Dictionary<string, string> AimedOrders = new(StringComparer.Ordinal)
		{
			{ "GeneralsBombAbility", "GeneralsBombAttack" },
			{ "GeneralsTargetedAttackAbility", "GeneralsTargetedAttackAbilityAttack" },
			{ "PortableChronoCA", "PortableChronoTeleport" },
			{ "TargetedAttackAbility", "TargetedAttackAbilityAttack" },
		};

		// One fixed time line per batch, in ticks. Every life is forced to its planned ending at EndAt; END is written at FinishAt.
		const int CreateAt = 1;
		const int LoadAt = 2;
		const int MoveAt = 10;
		const int AttackAt = 35;
		const int ExtraAttackStep = 15;
		const int DamageAt = 85;
		const int EndAt = 95;
		const int SecondAt = 145;
		const int SweepAt = 215;
		const int CloseAt = 245;
		const int FinishAt = 255;
		const int MaxExtras = 2;
		const int MaxPassengers = 5;

		readonly ActorLifeRunnerDevInfo info;
		readonly Queue<Life> solos = new();
		readonly Queue<Life> queue = new();
		readonly List<Life> groupLives = [];
		readonly List<Life> batch = [];
		readonly List<CPos> reserved = [];
		readonly HashSet<string> skip = new(StringComparer.Ordinal);
		readonly HashSet<string> solo = new(StringComparer.Ordinal);
		readonly HashSet<string> group = new(StringComparer.Ordinal);
		readonly Dictionary<Type, bool> deployTypes = [];
		readonly Dictionary<WeaponInfo, ActorInfo> targets = [];
		readonly HashSet<uint> baseline = [];

		World world;
		WorldRenderer renderer;
		OpenRA.Player ownerA, ownerB;
		List<ActorInfo> bodies;
		FileStream progress;
		string pass = "buildable";
		bool tech;
		int limit;
		bool active, primed, anchored;
		CPos anchor, view;
		int clock, lives, redone;

		public ActorLifeRunnerDev(ActorLifeRunnerDevInfo info)
		{
			this.info = info;
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			if (w.Type != WorldType.Regular)
				return;

			world = w;
			renderer = wr;
			ownerA = w.Players.FirstOrDefault(p => p.InternalName == info.OwnerA);
			ownerB = w.Players.FirstOrDefault(p => p.InternalName == info.OwnerB);
			if (ownerA == null || ownerB == null)
				throw new InvalidOperationException($"ActorLifeRunnerDev: the map needs the players {info.OwnerA} and {info.OwnerB}.");

			ReadControl();
			var logs = Path.Combine(Platform.SupportDir, "Logs");
			Directory.CreateDirectory(logs);
			progress = new FileStream(Path.Combine(logs, "actor_life_progress.log"), FileMode.Append, FileAccess.Write, FileShare.Read);
			BuildQueue();

			active = true;
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			progress?.Dispose();
			progress = null;
		}

		void Line(string text)
		{
			var bytes = Encoding.UTF8.GetBytes(text + "\n");
			progress.Write(bytes, 0, bytes.Length);
			progress.Flush(true);
		}

		void ReadControl()
		{
			var file = Path.Combine(Platform.SupportDir, "actor_life_control.txt");
			if (!File.Exists(file))
				return;

			foreach (var raw in File.ReadAllLines(file))
			{
				var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				if (parts.Length == 2 && parts[0] == "pass")
					pass = parts[1];
				else if (parts.Length == 2 && parts[0] == "tech")
					tech = parts[1] == "1";
				else if (parts.Length == 2 && parts[0] == "limit")
					limit = int.Parse(parts[1], CultureInfo.InvariantCulture);
				else if (parts.Length == 3 && parts[0] == "skip")
					skip.Add(parts[1] + " " + parts[2]);
				else if (parts.Length == 3 && parts[0] == "group")
					group.Add(parts[1] + " " + parts[2]);
				else if (parts.Length == 3 && parts[0] == "solo")
					solo.Add(parts[1] + " " + parts[2]);
				else if (parts.Length > 0 && !parts[0].StartsWith('#'))
					throw new FormatException($"actor_life_control.txt: unknown line '{raw}'.");
			}

			if (pass != "buildable" && pass != "other")
				throw new FormatException($"actor_life_control.txt: pass must be buildable or other, not '{pass}'.");
		}

		static bool Body(ActorInfo i) => i.HasTraitInfo<IHealthInfo>() && i.HasTraitInfo<IOccupySpaceInfo>();

		static string Domain(ActorInfo i)
		{
			if (i.HasTraitInfo<BuildingInfo>())
				return "b";

			if (i.HasTraitInfo<AircraftInfo>())
				return "a";

			var mobile = i.TraitInfoOrDefault<MobileInfo>();
			return mobile != null ? "m:" + mobile.Locomotor : "o";
		}

		// A trait class is named like its info class without "Info". True when one of the actor's traits can issue a deploy order.
		bool HasDeploy(ActorInfo i)
		{
			foreach (var traitInfo in i.TraitInfos<ITraitInfoInterface>())
			{
				var type = traitInfo.GetType();
				if (!deployTypes.TryGetValue(type, out var deploys))
				{
					var name = type.FullName;
					var trait = name != null && name.EndsWith("Info", StringComparison.Ordinal) ? type.Assembly.GetType(name[..^4]) : null;
					deploys = trait != null && typeof(IIssueDeployOrder).IsAssignableFrom(trait);
					deployTypes.Add(type, deploys);
				}

				if (deploys)
					return true;
			}

			return false;
		}

		ActorInfo PassengerFor(ActorInfo i)
		{
			var cargo = i.TraitInfoOrDefault<CargoInfo>();
			if (cargo == null || cargo.MaxWeight <= 0)
				return null;

			return bodies.FirstOrDefault(b => b.HasTraitInfo<IPositionableInfo>()
				&& b.TraitInfoOrDefault<PassengerInfo>() is { CargoType: not null } p && cargo.Types.Contains(p.CargoType));
		}

		ActorInfo CapturerFor(ActorInfo i)
		{
			var capturable = i.TraitInfos<CapturableInfo>();
			if (capturable.Count == 0)
				return null;

			return bodies.FirstOrDefault(b => b.HasTraitInfo<IPositionableInfo>()
				&& b.TraitInfos<CapturesInfo>().Any(c => capturable.Any(t => c.CaptureTypes.Overlaps(t.Types))));
		}

		ActorInfo TargetFor(WeaponInfo weapon)
		{
			if (!targets.TryGetValue(weapon, out var target))
			{
				target = bodies.FirstOrDefault(b => weapon.IsValidTarget(b.GetAllTargetTypes()));
				targets.Add(weapon, target);
			}

			return target;
		}

		List<Ending> Endings(ActorInfo i)
		{
			if (!Body(i))
				return [Ending.Bare];

			var endings = new List<Ending> { Ending.Kill };
			if (i.HasTraitInfo<SellableInfo>())
				endings.Add(Ending.Sell);

			if (HasDeploy(i))
				endings.Add(Ending.Deploy);

			if (PassengerFor(i) != null)
				endings.Add(Ending.Loaded);

			if (CapturerFor(i) != null)
				endings.Add(Ending.Capture);

			return endings;
		}

		void BuildQueue()
		{
			var all = world.Map.Rules.Actors.Values.Where(i => !i.Name.StartsWith('^'))
				.OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
			bodies = all.Where(i => i.HasTraitInfo<BuildableInfo>() && Body(i)).ToList();
			var pool = pass == "other"
				? all.Where(i => !i.HasTraitInfo<BuildableInfo>() && Body(i)).ToList()
				: all.Where(i => i.HasTraitInfo<BuildableInfo>()).ToList();

			// A pilot takes actors spread evenly over the names, so it meets all kinds.
			if (limit > 0 && pool.Count > limit)
			{
				var step = pool.Count / limit;
				pool = pool.Where((_, index) => index % step == 0).Take(limit).ToList();
			}

			var planned = new List<Life>();
			var skipped = 0;
			foreach (var i in pool)
			{
				var endings = Endings(i);
				Line($"PLAN {i.Name} {string.Join(",", endings.Select(e => e.ToString().ToLowerInvariant()))}");
				if (i.TraitInfos<SupportPowerInfo>().Count > 0)
					Line($"NOTE {i.Name} support-power-not-fired");

				var force = i.TraitInfoOrDefault<BuildableInfo>()?.ForceFaction;
				if (force != null)
					Line($"NOTE {i.Name} force-faction={force}");

				foreach (var ending in endings)
				{
					var life = new Life { Info = i, Ending = ending };
					if (group.Contains(life.Key))
					{
						life.Group = true;
						groupLives.Add(life);
					}
					else if (skip.Contains(life.Key))
						skipped++;
					else if (solo.Contains(life.Key))
					{
						life.Solo = true;
						solos.Enqueue(life);
					}
					else
						planned.Add(life);
				}
			}

			// One kind of actor per batch where possible, so a batch stays together on the map and in view.
			foreach (var life in planned.OrderBy(l => Domain(l.Info), StringComparer.Ordinal)
				.ThenBy(l => l.Info.Name, StringComparer.Ordinal).ThenBy(l => (int)l.Ending))
				queue.Enqueue(life);

			Line($"HEAD pass={pass} tech={(tech ? 1 : 0)} limit={limit} actors={pool.Count} rules_actors={all.Count} " +
				$"lives={queue.Count + solos.Count + groupLives.Count} solo={solos.Count} group={groupLives.Count} skipped={skipped} seed={world.LobbyInfo.GlobalSettings.RandomSeed} " +
				$"map={world.Map.Uid} batch={info.Batch}");
		}

		void Prime()
		{
			foreach (var a in world.Actors)
				baseline.Add(a.ActorID);

			foreach (var player in new[] { ownerA, ownerB })
			{
				var actor = player.PlayerActor;
				actor.ResolveOrder(new Order("DevUnlimitedPower", actor, false));
				if (tech)
					actor.ResolveOrder(new Order("DevEnableTech", actor, false));

				var dev = actor.TraitOrDefault<DeveloperMode>();
				Line($"OWNER {player.InternalName} faction={player.Faction.InternalName} unlimited_power={(dev != null && dev.UnlimitedPower ? 1 : 0)} " +
					$"all_tech={(dev != null && dev.AllTech ? 1 : 0)}");
			}

			primed = true;
		}

		void ITick.Tick(Actor self)
		{
			if (!active)
				return;

			if (!primed)
			{
				Prime();
				return;
			}

			if (batch.Count == 0)
			{
				if (!NextBatch())
				{
					Line($"DONE lives={lives} redone={redone} tick={world.WorldTick}");
					active = false;
					return;
				}

				clock = 0;
			}

			clock++;
			Step();
		}

		bool NextBatch()
		{
			reserved.Clear();
			anchored = false;
			var bounds = world.Map.Bounds;
			anchor = new MPos(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2).ToCPos(world.Map);
			if (solos.Count == 0 && groupLives.Count > 0)
			{
				// Lives that crashed together but not alone run once more as one batch.
				batch.AddRange(groupLives);
				groupLives.Clear();
			}
			else if (solos.Count > 0)
				batch.Add(solos.Dequeue());
			else
				while (batch.Count < info.Batch && queue.Count > 0)
					batch.Add(queue.Dequeue());

			return batch.Count > 0;
		}

		static CVec Slot(int index, bool alone) => alone ? CVec.Zero : new CVec(-17 + 11 * (index % 4), -5 + 10 * (index / 4 % 2));

		static string Mode(Life life) => life.Solo ? "solo" : life.Group ? "group" : "batch";

		static bool Alive(Actor a) => a != null && !a.IsDead && a.IsInWorld;

		void Step()
		{
			if (clock == CreateAt)
			{
				for (var i = 0; i < batch.Count; i++)
					Create(batch[i], i);

				Look();
			}

			foreach (var life in batch)
			{
				if (!life.Started)
					continue;

				// Seen at the start of a tick: a death seen at EndAt happened before the forced ending. Not looked for after the removal.
				if (life.DiedAt < 0 && clock <= CloseAt && life.Subject.IsDead)
					life.DiedAt = clock;

				if (clock >= AttackAt && clock <= EndAt)
					foreach (var arm in life.Arms)
						if (!arm.IsTraitDisabled && arm.FireDelay > 0)
							life.Fired.Add(arm.Info.Name + ":" + arm.Info.Weapon);

				var subject = life.Subject;
				if (clock == LoadAt && life.Ending == Ending.Loaded)
					Load(life);
				else if (clock == MoveAt && Alive(subject))
					subject.ResolveOrder(new Order("Move", subject, Target.FromCell(world, life.Cell + new CVec(0, 2)), false));
				else if (clock == AttackAt && life.Ending == Ending.Kill)
				{
					Attack(subject, life.Twin);
					Attack(life.Twin, subject);
				}
				else if (clock == DamageAt)
				{
					Hurt(subject, life.Twin);
					Hurt(life.Twin, subject);
				}
				else if (clock == EndAt)
					End(life);
				else if (clock == SecondAt && life.Ending == Ending.Deploy)
					Deploy(life);

				for (var e = 0; e < life.Extras.Count; e++)
					if (clock == AttackAt + ExtraAttackStep * (e + 1))
						Attack(subject, life.Extras[e]);
			}

			if (clock == SweepAt)
			{
				foreach (var life in batch)
					life.Captured = life.Started && !life.Subject.Disposed && life.Subject.Owner != ownerA;

				foreach (var a in world.Actors.Where(a => !a.Disposed && !baseline.Contains(a.ActorID)).ToArray())
				{
					var health = a.TraitOrDefault<IHealth>();
					if (health != null && !health.IsDead && a.IsInWorld)
						a.Kill(a);
				}
			}
			else if (clock == CloseAt)
				Remove();
			else if (clock == FinishAt)
				Finish();
		}

		bool Fits(ActorInfo i, CPos cell, bool spaced)
		{
			if (!world.Map.Contains(cell))
				return false;

			if (spaced)
				foreach (var r in reserved)
					if ((r - cell).LengthSquared < 9)
						return false;

			var building = i.TraitInfoOrDefault<BuildingInfo>();
			if (building != null)
				return world.CanPlaceBuilding(cell, i, building, null);

			var positionable = i.TraitInfoOrDefault<IPositionableInfo>();
			return positionable != null ? positionable.CanEnterCell(world, null, cell) : !world.ActorMap.AnyActorsAt(cell);
		}

		CPos? Spot(ActorInfo i, CPos near, int minRange, int maxRange, bool spaced, bool anywhere)
		{
			var range = Math.Min(maxRange, world.Map.Grid.MaximumTileSearchRange);
			foreach (var cell in world.Map.FindTilesInAnnulus(near, minRange, range))
				if (Fits(i, cell, spaced))
					return cell;

			if (anywhere)
				foreach (var cell in world.Map.AllCells)
					if (Fits(i, cell, spaced))
						return cell;

			return null;
		}

		Actor Spawn(ActorInfo i, OpenRA.Player owner, CPos cell)
		{
			var init = new TypeDictionary { new OwnerInit(owner), new LocationInit(cell) };

			// Aircraft start in the air, so anti-air weapons find a target and a shot-down aircraft falls.
			var aircraft = i.TraitInfoOrDefault<AircraftInfo>();
			if (aircraft != null)
				init.Add(new CenterPositionInit(world.Map.CenterOfCell(cell) + new WVec(0, 0, aircraft.CruiseAltitude.Length)));

			var force = i.TraitInfoOrDefault<BuildableInfo>()?.ForceFaction;
			if (force != null)
				init.Add(new FactionInit(force));

			reserved.Add(cell);
			return world.CreateActor(i.Name, init);
		}

		void Create(Life life, int index)
		{
			var i = life.Info;
			var mode = Mode(life);
			var want = anchor + Slot(index, life.Solo);
			if (life.Ending == Ending.Bare)
			{
				Line($"START {life.Key} mode={mode} tick={world.WorldTick}");
				life.Cell = want;
				life.Subject = world.CreateActor(i.Name, new TypeDictionary { new OwnerInit(ownerA), new LocationInit(want) });
				life.Started = true;
				return;
			}

			var cell = Spot(i, want, 0, 50, true, true);
			if (cell == null)
			{
				Line($"SKIP {life.Key} no-cell");
				return;
			}

			if (!anchored)
			{
				anchor = cell.Value - Slot(index, life.Solo);
				anchored = true;
			}

			Line($"START {life.Key} mode={mode} tick={world.WorldTick} cell={cell.Value.X},{cell.Value.Y}");
			life.Cell = cell.Value;
			life.Subject = Spawn(i, ownerA, cell.Value);
			life.Started = true;
			life.Arms = life.Subject.TraitsImplementing<Armament>().ToArray();
			if (life.Ending != Ending.Kill)
				return;

			// The enemy copy: every weapon that may hit its own kind fires at it, and the actor dies from a weapon where it can.
			var twin = Spot(i, cell.Value, 3, 8, true, false);
			if (twin != null)
				life.Twin = Spawn(i, ownerB, twin.Value);

			// One more target per weapon that cannot hit the copy (anti-air, anti-ship, anti-building), found in the rules by target type.
			var own = i.GetAllTargetTypes();
			foreach (var weapon in i.TraitInfos<ArmamentInfo>().Select(a => a.WeaponInfo).Where(w => w != null).Distinct())
			{
				if (life.Extras.Count >= MaxExtras)
					break;

				if (weapon.IsValidTarget(own))
					continue;

				var target = TargetFor(weapon);
				var at = target != null ? Spot(target, cell.Value, 4, 10, true, false) : null;
				if (at != null)
					life.Extras.Add(Spawn(target, ownerB, at.Value));
			}
		}

		void Look()
		{
			var cells = batch.Where(l => l.Started).Select(l => l.Cell).ToList();
			if (cells.Count == 0)
				return;

			view = new CPos(cells.Sum(c => c.X) / cells.Count, cells.Sum(c => c.Y) / cells.Count);
			renderer.Viewport.Center(world.Map.CenterOfCell(view));
			foreach (var life in batch)
				life.Offscreen = life.Started && life.Ending != Ending.Bare
					&& (Math.Abs(life.Cell.X - view.X) > info.ViewHalfWidth || Math.Abs(life.Cell.Y - view.Y) > info.ViewHalfHeight);
		}

		void Load(Life life)
		{
			var cargo = life.Subject.TraitOrDefault<Cargo>();
			var passenger = PassengerFor(life.Info);
			while (cargo != null && passenger != null && life.Loaded < MaxPassengers && Alive(life.Subject))
			{
				var p = world.CreateActor(false, passenger.Name, new TypeDictionary { new OwnerInit(ownerA) });
				if (!cargo.CanLoad(p))
				{
					p.Dispose();
					break;
				}

				cargo.Load(life.Subject, p);
				life.Loaded++;
			}
		}

		static void Attack(Actor attacker, Actor target)
		{
			if (Alive(attacker) && Alive(target))
				attacker.ResolveOrder(new Order("Attack", attacker, Target.FromActor(target), false));
		}

		static void Hurt(Actor victim, Actor attacker)
		{
			if (!Alive(victim))
				return;

			var health = victim.TraitOrDefault<IHealth>();
			if (health != null && !health.IsDead)
				victim.InflictDamage(Alive(attacker) ? attacker : victim, new Damage(health.MaxHP / 2));
		}

		// Some deploy orders open target picking, which changes World.OrderGenerator. Only unsynced code (the UI, bots) may do that:
		// issue the order as they do, close the picker again, and resolve the order here in the synced tick.
		void Deploy(Life life)
		{
			var subject = life.Subject;
			if (!Alive(subject))
				return;

			foreach (var deploy in subject.TraitsImplementing<IIssueDeployOrder>().ToArray())
			{
				if (!Alive(subject))
					break;

				if (!deploy.CanIssueDeployOrder(subject, false))
					continue;

				var order = Sync.RunUnsynced(world, () =>
				{
					var before = world.OrderGenerator;
					var issued = deploy.IssueDeployOrder(subject, false);
					if (world.OrderGenerator != before)
						world.CancelInputMode();

					return issued;
				});

				if (order == null)
					continue;

				subject.ResolveOrder(order);
				life.Deploys++;

				// Closing the picker would leave the ability itself untested: give it the target a player would pick, once.
				var trait = deploy.GetType().Name;
				if (AimedOrders.TryGetValue(trait, out var aimed) && life.Aimed.Add(deploy))
					Aim(life, trait, aimed);
			}
		}

		void Aim(Life life, string trait, string order)
		{
			var subject = life.Subject;
			if (!Alive(subject))
				return;

			var target = Target.Invalid;
			var name = "none";
			if (order == "PortableChronoTeleport")
			{
				var cell = Spot(life.Info, life.Cell, 3, 6, false, false);
				if (cell != null)
				{
					target = Target.FromCell(world, cell.Value);
					name = "cell";
				}
			}
			else
			{
				var prey = Prey(life, trait);
				if (prey != null)
				{
					target = Target.FromActor(prey);
					name = prey.Info.Name;
				}
			}

			if (target.Type != TargetType.Invalid)
				subject.ResolveOrder(new Order(order, subject, target, false));

			Line($"AIM {life.Key} trait={trait} target={name} activity={subject.CurrentActivity?.GetType().Name ?? "none"} tick={world.WorldTick}");
		}

		// One more actor that a weapon of the ability may hit, found in the rules like the other targets. An enemy, or our own where the
		// ability takes no enemy. The armament names are read by field name: this assembly does not reference the Generals one.
		Actor Prey(Life life, string trait)
		{
			var names = new HashSet<string>(StringComparer.Ordinal);
			var relations = PlayerRelationship.Enemy;
			foreach (var traitInfo in life.Info.TraitInfos<ITraitInfoInterface>())
			{
				var type = traitInfo.GetType();
				if (type.Name != trait + "Info")
					continue;

				if (type.GetField("ArmamentNames")?.GetValue(traitInfo) is string[] many)
					names.UnionWith(many);

				if (type.GetField("ArmamentName")?.GetValue(traitInfo) is string one)
					names.Add(one);

				if (type.GetField("TargetRelationships")?.GetValue(traitInfo) is PlayerRelationship allowed)
					relations = allowed;
			}

			var owner = relations.HasRelationship(PlayerRelationship.Enemy) ? ownerB : ownerA;
			foreach (var arm in life.Subject.TraitsImplementing<Armament>().Where(a => names.Contains(a.Info.Name)))
			{
				var prey = arm.Weapon != null ? TargetFor(arm.Weapon) : null;
				var at = prey != null ? Spot(prey, life.Cell, 2, 6, false, false) : null;
				if (at != null)
					return Spawn(prey, owner, at.Value);
			}

			return null;
		}

		void End(Life life)
		{
			var subject = life.Subject;
			if (life.Ending == Ending.Bare)
			{
				if (!subject.Disposed)
					subject.Dispose();

				return;
			}

			if (!Alive(subject))
				return;

			switch (life.Ending)
			{
				case Ending.Kill:
				case Ending.Loaded:
					subject.Kill(Alive(life.Twin) ? life.Twin : subject);
					if (subject.IsDead)
					{
						life.DiedAt = EndAt;
						life.Harness = true;
					}

					break;
				case Ending.Sell:
					subject.ResolveOrder(new Order("Sell", subject, false));
					break;
				case Ending.Deploy:
					Deploy(life);
					break;
				case Ending.Capture:
					var capturer = CapturerFor(life.Info);
					var at = capturer != null ? Spot(capturer, life.Cell, 1, 6, false, false) : null;
					if (at != null)
					{
						var actor = Spawn(capturer, ownerB, at.Value);
						actor.ResolveOrder(new Order("CaptureActor", actor, Target.FromActor(subject), false));
					}

					break;
			}
		}

		void Remove()
		{
			foreach (var a in world.Actors.Where(a => !a.Disposed && !baseline.Contains(a.ActorID)).ToArray())
				a.Dispose();
		}

		// Ten ticks after the removal: a crash while an actor is removed must happen before its END line is written.
		void Finish()
		{
			foreach (var life in batch)
			{
				if (!life.Started)
					continue;

				// The planned ending did not happen (a neighbour's blast, or out of view): once more, alone.
				var early = life.Ending != Ending.Kill && life.Ending != Ending.Bare && !life.Harness && life.DiedAt >= 0 && life.DiedAt <= EndAt;
				if ((early || life.Offscreen) && !life.Retry && !life.Solo && !life.Group)
				{
					Line($"REDO {life.Key} reason={(early ? "early-death" : "out-of-view")} died={life.DiedAt} tick={world.WorldTick}");
					solos.Enqueue(new Life { Info = life.Info, Ending = life.Ending, Solo = true, Retry = true });
					redone++;
					continue;
				}

				var cause = life.Harness ? "harness" : life.DiedAt < 0 ? "sweep" : life.DiedAt <= EndAt ? "early" : "after-end";
				var all = life.Arms.Select(a => a.Info.Name + ":" + a.Info.Weapon).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
				var unfired = life.Ending == Ending.Kill ? all.Where(n => !life.Fired.Contains(n)).ToList() : new List<string>();
				Line($"END {life.Key} mode={Mode(life)} tick={world.WorldTick} died={life.DiedAt} cause={cause} " +
					$"twin={(life.Twin != null ? 1 : 0)} extras={life.Extras.Count} loaded={life.Loaded} deploys={life.Deploys} " +
					$"captured={(life.Captured ? 1 : 0)} view={(life.Offscreen ? 0 : 1)} " +
					$"fired={string.Join("|", life.Fired)} unfired={string.Join("|", unfired)}");
				lives++;
			}

			batch.Clear();
		}
	}
}
#endif
