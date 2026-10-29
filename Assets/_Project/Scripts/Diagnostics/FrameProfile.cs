using Unity.Profiling;

namespace Bushfire.Diagnostics
{
    // Same marker boundaries before/after. No simulation branches or sampling allocations.
    public static class FrameProfile
    {
        public static readonly ProfilerMarker Grid = new("Bushfire.Grid.Tick");
        public static readonly ProfilerMarker GridWorker = new("Bushfire.Grid.Worker.Tick");
        public static ProfilerMarker GridForThread => System.Threading.Thread.CurrentThread.IsThreadPoolThread ? GridWorker : Grid;
        public static readonly ProfilerMarker Units = new("Bushfire.Units.Tick");
        public static readonly ProfilerMarker Cells = new("Bushfire.Render.Cells");
        public static readonly ProfilerMarker Meshes = new("Bushfire.Render.Meshes");
        public static readonly ProfilerMarker Trees = new("Bushfire.Render.Trees");
        public static readonly ProfilerMarker Overlays = new("Bushfire.Render.Overlays");
        public static readonly ProfilerMarker UI = new("Bushfire.UI.IMGUI");
    }
}
