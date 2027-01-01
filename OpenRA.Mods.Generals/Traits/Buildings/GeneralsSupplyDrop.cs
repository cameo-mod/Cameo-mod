#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project), 2026-12-21.
 *
 * Retail AmericaSupplyDropZone: OCLUpdate every 120,000 ms (the first delivery 120 s after it stands; while disabled or unpowered the timer
 * stands still) runs OCL_AmericaSupplyDropZoneCrateDrop: an AmericaJetCargoPlane enters at the nearest map edge and parachutes 6 crates onto the
 * zone, 350 ms apart. The building the crates land on collects them. The plane can be shot down; crates not yet out are lost. The plane flies to
 * the spot it was sent to whatever happens to the zone: a captured zone collects for its captor, and crates with no zone lie there for anyone.
 * Retail shows a countdown on the selected zone; ours shows the engine's bar.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Effects;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public static class GeneralsSupplyDropRules
	{
		/// <summary>The money in crate number index of count: the shares add up to the delivery.</summary>
		public static int Share(int amount, int count, int index)
		{
			return amount / count + (index < amount % count ? 1 : 0);
		}

		/// <summary>Which of the four map edges is closest, as the index of the smallest distance (the first one on a tie).</summary>
		public static int NearestEdge(int[] distances)
		{
			var best = 0;
			for (var i = 1; i < distances.Length; i++)
				if (distances[i] < distances[best])
					best = i;

			return best;
		}

		/// <summary>Where a falling crate is between the plane and its landing spot, by the height it still has.</summary>
		public static int Lerp(int from, int to, int fallen, int total)
		{
			return total <= 0 || fallen >= total ? to : from + (int)((long)(to - from) * fallen / total);
		}
	}

	[Desc("A cargo plane flies in every so often and parachutes money onto this building.")]
	public class GeneralsSupplyDropInfo : PausableConditionalTraitInfo, Requires<IOccupySpaceInfo>
	{
		[Desc("Ticks between deliveries; the first one comes this long after the trait starts.")]
		public readonly int Interval = 3600;

		[Desc("Money in one delivery, before this actor's cash trickler modifiers.")]
		public readonly int Amount = 3600;

		public readonly int Crates = 6;

		[ActorReference]
		[Desc("The plane: an aircraft with GeneralsSupplyPlane.")]
		public readonly string Plane = "usa_supplyplane";

		[ActorReference]
		[Desc("The crate that lies on the ground when the building is gone.")]
		public readonly string LooseCrate = "usa_supplycrate";

		[Desc("Percentage of the money given as player experience.")]
		public readonly int PlayerExperienceModifier = 20;

		[Desc("How far outside the map the plane starts and leaves.")]
		public readonly WDist Cordon = new(5120);

		public readonly string LandingSound = "gcramona.wav";

		public readonly Color BarColor = Color.LimeGreen;

		public override object Create(ActorInitializer init) { return new GeneralsSupplyDrop(this); }
	}

	public class GeneralsSupplyDrop : PausableConditionalTrait<GeneralsSupplyDropInfo>, ITick, ISelectionBar
	{
		int ticks;

		public GeneralsSupplyDrop(GeneralsSupplyDropInfo info)
			: base(info)
		{
			ticks = info.Interval;
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused || --ticks > 0)
				return;

			ticks = Info.Interval;
			self.World.AddFrameEndTask(w => Launch(self));
		}

		void Launch(Actor self)
		{
			if (self.IsDead || !self.IsInWorld)
				return;

			var map = self.World.Map;
			var altitude = map.Rules.Actors[Info.Plane].TraitInfo<AircraftInfo>().CruiseAltitude.Length;
			var target = self.CenterPosition + new WVec(0, 0, altitude);
			var ways = new[] { new WVec(0, -1024, 0), new WVec(1024, 0, 0), new WVec(0, 1024, 0), new WVec(-1024, 0, 0) };
			var edge = GeneralsSupplyDropRules.NearestEdge(ways.Select(d => map.DistanceToEdge(target, d).Length).ToArray());
			var from = ways[edge];
			var start = target + from * (map.DistanceToEdge(target, from) + Info.Cordon).Length / 1024;
			var end = target - from * (map.DistanceToEdge(target, -from) + Info.Cordon).Length / 1024;

			var plane = self.World.CreateActor(Info.Plane,
			[
				new CenterPositionInit(start),
				new OwnerInit(self.Owner),
				new FacingInit((-from).Yaw),
			]);

			plane.Trait<GeneralsSupplyPlane>().Assign(self, self.CenterPosition);
			plane.QueueActivity(false, new Fly(plane, Target.FromPos(end)));
			plane.QueueActivity(new RemoveSelf());
			Log.Write("debug", "GeneralsSupplyDrop: plane for " + self.Info.Name + " " + self.ActorID + " tick " + self.World.WorldTick);
		}

		float ISelectionBar.GetValue() { return IsTraitDisabled ? 0 : 1 - (float)ticks / Info.Interval; }
		Color ISelectionBar.GetColor() { return Info.BarColor; }
		bool ISelectionBar.DisplayWhenEmpty => false;
	}

	[Desc("The supply plane: parachutes the crates when it is over the building it was sent to.")]
	public class GeneralsSupplyPlaneInfo : TraitInfo
	{
		public readonly WDist DropRange = new(3072);

		[Desc("Ticks between two crates (retail DropDelay 350 ms).")]
		public readonly int DropInterval = 10;

		[Desc("Height a crate loses in a tick.")]
		public readonly int FallRate = 20;

		public readonly string CrateImage = "scrate";

		[SequenceReference(nameof(CrateImage))]
		public readonly string CrateSequence = "idle";

		public readonly string CratePalette = "ra_temperat";

		public readonly string ParachuteImage = "parach";

		[SequenceReference(nameof(ParachuteImage))]
		public readonly string ParachuteSequence = "idle";

		[SequenceReference(nameof(ParachuteImage))]
		public readonly string ParachuteOpeningSequence = "open";

		[Desc("Player palette prefix for the parachute.")]
		public readonly string ParachutePalette = "raplayer";

		public override object Create(ActorInitializer init) { return new GeneralsSupplyPlane(this); }
	}

	public class GeneralsSupplyPlane : ITick
	{
		static readonly WVec[] Spread =
		[
			new(-512, -384, 0), new(0, -384, 0), new(512, -384, 0), new(-512, 384, 0), new(0, 384, 0), new(512, 384, 0)
		];

		readonly GeneralsSupplyPlaneInfo info;
		Actor zone;
		GeneralsSupplyDropInfo order;
		WPos spot;
		int wait;
		int dropped;

		public GeneralsSupplyPlane(GeneralsSupplyPlaneInfo info)
		{
			this.info = info;
		}

		public void Assign(Actor building, WPos position)
		{
			zone = building;
			order = building.Info.TraitInfo<GeneralsSupplyDropInfo>();
			spot = position;
		}

		void ITick.Tick(Actor self)
		{
			// The range only starts the drop: at its speed the plane leaves it after 4 of the 6 crates (December 22nd game), and retail's plane
			// puts out its whole load once it has begun.
			if (order == null || dropped >= order.Crates || --wait > 0 || (dropped == 0 && (self.CenterPosition - spot).HorizontalLength > info.DropRange.Length))
				return;

			wait = info.DropInterval;
			var index = dropped++;
			var crate = new GeneralsSupplyCrateEffect(self.World, info, order, zone, self.Owner, self.CenterPosition,
				spot + Spread[index % Spread.Length], GeneralsSupplyDropRules.Share(order.Amount, order.Crates, index));
			self.World.AddFrameEndTask(w => w.Add(crate));
		}
	}

	sealed class GeneralsSupplyCrateEffect : IEffect
	{
		readonly GeneralsSupplyPlaneInfo info;
		readonly GeneralsSupplyDropInfo order;
		readonly Actor zone;
		readonly Player sender;
		readonly WPos from;
		readonly WPos to;
		readonly int money;
		readonly Animation crate;
		readonly Animation chute;
		WPos pos;

		public GeneralsSupplyCrateEffect(World world, GeneralsSupplyPlaneInfo info, GeneralsSupplyDropInfo order, Actor zone, Player sender, WPos from, WPos to, int money)
		{
			this.info = info;
			this.order = order;
			this.zone = zone;
			this.sender = sender;
			this.from = from;
			this.to = to;
			this.money = money;
			pos = from;
			crate = new Animation(world, info.CrateImage);
			crate.PlayRepeating(info.CrateSequence);
			chute = new Animation(world, info.ParachuteImage);
			chute.PlayThen(info.ParachuteOpeningSequence, () => chute.PlayRepeating(info.ParachuteSequence));
		}

		void IEffect.Tick(World world)
		{
			crate.Tick();
			chute.Tick();
			var height = pos.Z - info.FallRate;
			var total = from.Z - to.Z;
			var fallen = from.Z - height;
			pos = new WPos(GeneralsSupplyDropRules.Lerp(from.X, to.X, fallen, total), GeneralsSupplyDropRules.Lerp(from.Y, to.Y, fallen, total),
				System.Math.Max(height, to.Z));
			if (height > to.Z)
				return;

			world.AddFrameEndTask(w =>
			{
				w.Remove(this);
				Land(w);
			});
		}

		void Land(World world)
		{
			if (zone.IsDead || !zone.IsInWorld)
			{
				LeaveCrate(world);
				return;
			}

			var owner = zone.Owner;
			var amount = OpenRA.Mods.Common.Util.ApplyPercentageModifiers(money, zone.TraitsImplementing<ICashTricklerModifier>().Select(m => m.GetCashTricklerModifier()).ToArray());
			amount = owner.PlayerActor.Trait<PlayerResources>().ChangeCash(amount);
			owner.PlayerActor.TraitOrDefault<PlayerExperience>()?.GiveExperience(OpenRA.Mods.Common.Util.ApplyPercentageModifiers(amount, new[] { order.PlayerExperienceModifier }));
			if (amount != 0 && !world.FogObscures(to))
				world.Add(new FloatingText(to, owner.Color, FloatingText.FormatCashTick(amount), 30));

			Game.Sound.Play(SoundType.World, order.LandingSound, to);
			Log.Write("debug", "GeneralsSupplyDrop: crate paid " + amount + " to " + owner.InternalName + " tick " + world.WorldTick);
		}

		void LeaveCrate(World world)
		{
			var rules = world.Map.Rules.Actors[order.LooseCrate];
			var positionable = rules.TraitInfo<CrateInfo>();
			var cell = world.Map.FindTilesInCircle(world.Map.CellContaining(to), 4)
				.Where(c => positionable.GetAvailableSubCell(world, c) != SubCell.Invalid)
				.Cast<CPos?>()
				.FirstOrDefault();
			if (cell == null)
				return;

			world.CreateActor(order.LooseCrate, [new LocationInit(cell.Value), new OwnerInit(world.WorldActor.Owner)]);
			Log.Write("debug", "GeneralsSupplyDrop: no zone left, crate on the ground " + cell.Value + " (sent by " + sender.InternalName + ") tick " + world.WorldTick);
		}

		IEnumerable<IRenderable> IEffect.Render(WorldRenderer wr)
		{
			if (wr.World.FogObscures(pos))
				return [];

			return crate.Render(pos, wr.Palette(info.CratePalette))
				.Concat(chute.Render(pos + new WVec(0, 0, 427), wr.Palette(info.ParachutePalette + sender.InternalName)));
		}
	}
}
