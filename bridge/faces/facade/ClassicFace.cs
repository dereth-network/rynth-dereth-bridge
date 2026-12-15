// The RynthAi dashboard's Classic look as a face of its own: the engine draws it inside its own dashboard
// window (RynthAiFace, not carried here: RynthAi draws its dashboard itself), so here it has its own window,
// drawn as the engine's dashboard draws it while the Classic look is on.

using System.Numerics;
using RynthCore.Engine.ImGuiBackend.Panels.Classic;
using RynthCore.Engine.UI;
using RynthCore.Engine.UI.Data;

namespace RynthCore.Engine.ImGuiBackend.Panels
{
    internal sealed class ClassicFace : IImGuiPanel
    {
        public const string Title = "Classic";
        private static readonly RynthAiSnapshot Empty = new();
        private readonly ClassicDashboard _classic = new();

        private static float K => PanelTextScale.Factor(ImGuiFonts.CurrentStep);

        public Vector2? MinSize => _classic.MinSize(K);

        public void OnShown()
        {
            UiSources.RynthAi.Subscribe();
            UiSources.RynthAi.RequestRefresh();
            _classic.OnShown();
        }

        public void OnHidden()
        {
            UiSources.RynthAi.Unsubscribe();
            _classic.OnHidden();
        }

        public void Draw()
        {
            RynthAiView? view = UiSources.RynthAi.Current?.Value;
            _classic.Draw(view, view?.Raw ?? Empty, K);
        }
    }
}
