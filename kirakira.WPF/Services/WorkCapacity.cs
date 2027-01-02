using System;
using System.IO;

namespace kirakira.WPF.Services
{
    internal static class WorkCapacity
    {
        internal static bool Fits(long free,long needed,bool recording)
            => free>=0 && needed>=0 && free-needed >= (recording?2048L:256L)*1024*1024;

        internal static bool Available(string path,long needed)
        {
            try{
                var volume=Path.GetPathRoot(Path.GetFullPath(path));
                if(string.IsNullOrEmpty(volume)||volume.StartsWith(@"\\",StringComparison.Ordinal))return true;
                return Fits(new DriveInfo(volume).AvailableFreeSpace,needed,LocalInference.Recording);
            }catch(IOException){return true;}catch(UnauthorizedAccessException){return true;}
        }
    }
}
