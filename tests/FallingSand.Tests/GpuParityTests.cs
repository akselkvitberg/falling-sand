using FallingSand.Core;
using FallingSand.Fast.Gpu;

namespace FallingSand.Tests;

public static class Gpu
{
    public static ISimulation Create(int width, int height, uint seed) => new GpuSimulation(width, height, seed);
}

public class GpuStormTests() : ScenarioParity(Gpu.Create, "storm");
public class GpuHourglassTests() : ScenarioParity(Gpu.Create, "hourglass");
public class GpuDamTests() : ScenarioParity(Gpu.Create, "dam");
public class GpuBeachTests() : ScenarioParity(Gpu.Create, "beach");
public class GpuEditingTests() : EditingParity(Gpu.Create);
