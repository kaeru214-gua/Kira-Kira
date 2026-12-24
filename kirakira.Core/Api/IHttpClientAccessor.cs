using System.Net.Http;
using System.Threading.Tasks;

namespace kirakira.Core.Api
{
    public interface ICookieTester
    {
        Task<(bool, string)> TestCookieAsync();
    }
}
