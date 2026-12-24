using Newtonsoft.Json;

namespace kirakira.Core.Api
{
    internal class BilibiliApiResponse<T> where T : class
    {
        [JsonProperty("code")]
        public int? Code { get; set; }

        [JsonProperty("data")]
        public T? Data { get; set; }
    }
}
