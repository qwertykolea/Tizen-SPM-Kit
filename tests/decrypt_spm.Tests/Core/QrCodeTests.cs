using System.IO;
using decrypt_spm.Core.Qr;
using Xunit;

namespace decrypt_spm.Tests.Core
{
    public class QrCodeTests
    {
        [Fact]
        public void GenerateQrCode_ProducesValidPngHeader()
        {
            var qrGen = new QRCodeGenerator();
            var qrData = qrGen.CreateQrCode("http://192.168.1.100:8088", QRCodeGenerator.ECCLevel.M);
            var qrCode = new PngByteQRCode(qrData);
            byte[] bytes = qrCode.GetGraphic(3);

            Assert.NotNull(bytes);
            Assert.True(bytes.Length > 50);

            // PNG magic header: 0x89, 'P', 'N', 'G', 0x0D, 0x0A, 0x1A, 0x0A
            Assert.Equal(0x89, bytes[0]);
            Assert.Equal((byte)'P', bytes[1]);
            Assert.Equal((byte)'N', bytes[2]);
            Assert.Equal((byte)'G', bytes[3]);
        }
    }
}
