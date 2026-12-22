using System;

namespace System.Runtime.CompilerServices
{
    /// <summary>Sample intrinsic marker attribute (mirrors the runtime's internal attribute shape).</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class IntrinsicAttribute : Attribute
    {
    }
}

namespace DnSpy.SampleLibrary
{
    public static class IntrinsicSample
    {
        [System.Runtime.CompilerServices.Intrinsic]
        public static int IntrinsicAdd(int a, int b) => a + b;
    }
}
