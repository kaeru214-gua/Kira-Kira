#nullable enable
using System;
using System.IO;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    internal static class ProfileFile
    {
        // A bad or interrupted write must not replace the only usable backup.
        internal static T? Read<T>(string path) where T:class
        {
            Exception? problem=null;
            foreach(var candidate in new[]{path,Path.ChangeExtension(path,"backup"+Path.GetExtension(path))})
            {
                try{
                    var text=File.ReadAllText(candidate);
                    var model=JsonConvert.DeserializeObject<T>(text,new JsonSerializerSettings{
                        TypeNameHandling=TypeNameHandling.None,MaxDepth=64});
                    if(model==null)throw new InvalidDataException("配置文件为空");
                    if(candidate!=path)Serilog.Log.Warning("使用上一次可读的配置 {File}",Path.GetFileName(path));
                    return model;
                }
                catch(FileNotFoundException){}
                catch(DirectoryNotFoundException){}
                catch(Exception ex)when(ex is JsonException||ex is IOException||ex is InvalidDataException){problem=ex;}
            }
            if(problem!=null)throw new InvalidDataException("设置损坏，请从工具箱恢复备份。",problem);
            return null;
        }
    }
}
