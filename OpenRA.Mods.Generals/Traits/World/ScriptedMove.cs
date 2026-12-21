#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Linq;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules (A48/A49 Technical film, the movement films). At tick Delay every actor of the player Player whose type is in Types is sent along the cells in Cells:",
		"the first with a Move order, the others queued (as shift-click does), so the vehicle drives the path and turns at each corner. Once. It does nothing in any other map.")]
	public class ScriptedMoveInfo : TraitInfo
	{
		[FieldLoader.Require]
		public readonly string Player = null;

		[FieldLoader.Require]
		public readonly string[] Types = Array.Empty<string>();

		[FieldLoader.Require]
		[Desc("The path as a flat list x1, y1, x2, y2, ...")]
		public readonly int[] Cells = Array.Empty<int>();

		[Desc("World tick of the first order.")]
		public readonly int Delay = 30;

		[Desc("Each actor of a type starts its path shifted by this many cells along y per actor, so several do not drive over one another (0: all the same cells).")]
		public readonly int RowSpacing = 0;

		public override object Create(ActorInitializer init) { return new ScriptedMove(this); }
	}

	public class ScriptedMove : ITick
	{
		readonly ScriptedMoveInfo info;
		bool done;

		public ScriptedMove(ScriptedMoveInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			if (done || self.World.WorldTick < info.Delay)
				return;

			done = true;
			var row = 0;
			foreach (var a in self.World.Actors.Where(a => !a.IsDead && a.IsInWorld && a.Owner.InternalName == info.Player && info.Types.Contains(a.Info.Name)).OrderBy(a => a.ActorID))
			{
				var first = true;
				for (var i = 0; i + 1 < info.Cells.Length; i += 2)
				{
					var cell = new CPos(info.Cells[i], info.Cells[i + 1] + row * info.RowSpacing);
					self.World.IssueOrder(new Order("Move", a, Target.FromCell(self.World, cell), !first));
					first = false;
				}

				Log.Write("debug", "ScriptedMove: tick " + self.World.WorldTick + " " + a.Info.Name + " " + a.ActorID + " sent along " + info.Cells.Length / 2 + " cells");
				row++;
			}
		}
	}
}
