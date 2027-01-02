// GPLv3-compatible classic dnSpy NRT helper contract.
namespace System
{
    public static class string2
    {
        public static bool IsNullOrEmpty(string? s) => string.IsNullOrEmpty(s);
        public static bool IsNullOrWhiteSpace(string? s) => string.IsNullOrWhiteSpace(s);
    }
}
