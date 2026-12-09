using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.TokenProtector
{
    public class PlainTokenProtector : ITokenProtector
    {
        public string Protect(string plain) => plain;
        public string? Unprotect(string? stored) => stored;
    }
}
