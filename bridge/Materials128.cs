using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Globalization;
internal static unsafe partial class Program
{
    private static void Configure129(ProcessStartInfo game,string directory,VrFitProfile p)
    {
        void Set(string name,int value)
        {
            game.ArgumentList.Add("+"+name);
            game.ArgumentList.Add(value.ToString(CultureInfo.InvariantCulture));
        }
        Set("r_Tesselation",p.DxTessellation?1:0);
        Set("r_UsePOM",p.PomEnabled?1:0);
        Set("r_ssdo",p.SsdoEnabled?1:0);

    }
}
