using System.Reflection;

namespace TiaNsvci
{
    /// <summary>The app version, taken from the single Version.cs.</summary>
    public static class AppVersion
    {
        public static string Current { get; } = Read();

        private static string Read()
        {
            var asm = typeof(AppVersion).Assembly;
            var info = (AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(
                asm, typeof(AssemblyInformationalVersionAttribute));
            return info != null ? info.InformationalVersion : asm.GetName().Version.ToString(3);
        }
    }
}
