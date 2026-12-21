#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// A154 / A14 tier 3, the builders (2026-12-10; lead 16:17). In Zero Hour the dozer answers a construct order with VoiceBuildResponse
	// (CommandXlat.cpp 473-479) and answers a placement it cannot make with VoiceNoBuild (PlaceEventTranslator.cpp 296-301). The pack's builders are the mobile construction
	// vehicles (A17), which build by deploying: the DeployTransform order is the construct order, and a deploy the cell does not allow is the refused placement
	// (Transforms.DeployTransform plays only an EVA line then, Transforms.cs 156-172). VoiceTaskComplete (DozerAIUpdate.cpp 639-641) is not here: tools/wire-build-complete-voice.py
	// already plays the builder's line when a structure finishes.
	// Transforms answers DeployTransform with its own Voice first (it is built before a trait added by yaml); tools/wire-mcv-voices.py gives it a Voice key with no clips (a key with
	// no clips plays nothing and returns false, so VoiceExts asks the next IOrderVoice, this one). No engine or Cameo file changes.
	[Desc("Plays the Zero Hour BuildResponse and NoBuild voice lines for a builder that deploys into a structure.")]
	public class GeneralsDeployVoiceInfo : TraitInfo
	{
		[VoiceReference]
		[Desc("Phrase for a deploy order the actor can carry out (stock VoiceBuildResponse).")]
		public readonly string BuildResponseVoice = null;

		[VoiceReference]
		[Desc("Phrase for a deploy order the actor cannot carry out where it stands (stock VoiceNoBuild).")]
		public readonly string NoBuildVoice = null;

		public override object Create(ActorInitializer init) { return new GeneralsDeployVoice(this); }
	}

	public class GeneralsDeployVoice : INotifyCreated, IOrderVoice
	{
		readonly GeneralsDeployVoiceInfo info;
		Transforms transforms;

		public GeneralsDeployVoice(GeneralsDeployVoiceInfo info)
		{
			this.info = info;
		}

		static void Say(World w, string actor, string option, string phrase)
		{
			Log.Write("debug", "GeneralsDeployVoice: " + actor + " " + option + " " + phrase + " tick " + w.WorldTick);
		}

		void INotifyCreated.Created(Actor self)
		{
			transforms = self.TraitOrDefault<Transforms>();
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (order.OrderString != "DeployTransform" || transforms == null || transforms.IsTraitDisabled || transforms.IsTraitPaused)
				return null;

			if (!order.Queued && !transforms.CanDeploy())
			{
				if (info.NoBuildVoice != null)
					Say(self.World, self.Info.Name, "NoBuild", info.NoBuildVoice);

				return info.NoBuildVoice;
			}

			if (info.BuildResponseVoice != null)
				Say(self.World, self.Info.Name, "BuildResponse", info.BuildResponseVoice);

			return info.BuildResponseVoice;
		}
	}
}
