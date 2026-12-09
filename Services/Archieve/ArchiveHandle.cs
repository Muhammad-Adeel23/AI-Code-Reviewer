using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Services.Archieve
{
    public sealed class ArchiveHandle : IAsyncDisposable
    {
        private readonly HttpResponseMessage _response;
        public Stream Stream { get; }

        public ArchiveHandle(HttpResponseMessage response, Stream stream) { _response = response; Stream = stream; }

        public async ValueTask DisposeAsync()
        {
            await Stream.DisposeAsync();
            _response.Dispose();
        }
    }
}
