using System;
using System.Collections;
using System.Collections.Generic;

namespace decrypt_spm.Core.Qr
{
    public sealed class QRCodeData : IDisposable
    {
        public List<BitArray> ModuleMatrix { get; set; }
        public int Version { get; private set; }

        public QRCodeData(int version)
        {
            Version = version;
            int size = 21 + (version - 1) * 4;
            ModuleMatrix = new List<BitArray>(size);
            for (int i = 0; i < size; i++)
                ModuleMatrix.Add(new BitArray(size));
        }

        public void Dispose()
        {
            ModuleMatrix = null!;
            Version = 0;
        }
    }
}
