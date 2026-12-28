using System.Reflection;
using System.Runtime.Versioning;
[assembly: AssemblyTitle("序列帧转 GIF")]
[assembly: AssemblyDescription("将横排、竖排序列帧或配有 .meta 的 VPet 图集转为循环 GIF")]
[assembly: AssemblyProduct("序列帧转 GIF")]
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: AssemblyFileVersion("1.5.0.0")]
#if VPET
[assembly: AssemblyCompany("Dgevoil")]
[assembly: TargetFramework(".NETCoreApp,Version=v8.0", FrameworkDisplayName = ".NET 8.0")]
#else
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
#endif
