using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.TokenProtector
{
    public interface ITokenProtector
    {
        string Protect(string plain);
        string? Unprotect(string? stored);
    }
}
