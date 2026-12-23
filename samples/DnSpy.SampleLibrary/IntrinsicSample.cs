using System;

namespace DnSpy.SampleLibrary
{
    /// <summary>Sample intrinsic marker attribute (mirrors the runtime's internal attribute shape).</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class IntrinsicAttribute : Attribute
    {
    }

    public static class IntrinsicSample
    {
        [Intrinsic]
        public static int IntrinsicAdd(int a, int b) => a + b;
    }
}
