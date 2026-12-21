using System.IO;
using System.Xml;
using Ionic.Zlib;

namespace Ionic.Zlib
{
    /// <summary>Synthetic mirror of the game's embedded DotNetZip CompressionMode enum.</summary>
    public enum CompressionMode
    {
        Compress = 0,
        Decompress = 1,
    }

    /// <summary>
    /// Synthetic stand-in for the game's embedded DotNetZip <c>Ionic.Zlib.ZlibStream</c> (1.6.15 shape: public
    /// <c>(Stream, CompressionMode)</c> constructor and public static <c>byte[] CompressBuffer(byte[])</c>), backed by the
    /// BCL zlib codec so the fixture save path can be executed on the test host.
    /// </summary>
    public class ZlibStream : Stream
    {
        public static int CompressBufferCalls;
        public static int DecompressStreamCalls;

        private readonly System.IO.Compression.ZLibStream _inner;

        public ZlibStream(Stream stream, CompressionMode mode)
        {
            if (mode == CompressionMode.Decompress)
            {
                DecompressStreamCalls++;
            }

            _inner = new System.IO.Compression.ZLibStream(
                stream,
                mode == CompressionMode.Compress ? System.IO.Compression.CompressionMode.Compress : System.IO.Compression.CompressionMode.Decompress,
                leaveOpen: true);
        }

        public static byte[] CompressBuffer(byte[] b)
        {
            CompressBufferCalls++;
            using var output = new MemoryStream();
            using (var compressor = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
            {
                compressor.Write(b, 0, b.Length);
            }

            return output.ToArray();
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

namespace StardewValley
{
    public static class LegacyShims
    {
        public static void MoveFileWithOverwrite(string sourceFileName, string destFileName) => File.Move(sourceFileName, destFileName, overwrite: true);
    }

    /// <summary>
    /// Synthetic mirror of StardewValley.SaveGame (1.6.15 shape): <c>getSaveEnumerator()</c> writes the main save with
    /// <c>fstream.Write(buffer1, 0, buffer1.Length)</c> (hoisted <c>fstream</c>/<c>buffer1</c> state-machine fields) and
    /// plain-XML <c>SaveGameInfo</c>, then renames the temp files; <c>TryReadSaveFile</c> peeks the first byte and wraps
    /// the stream in <c>Ionic.Zlib.ZlibStream(stream, CompressionMode.Decompress)</c> when it is 120 (0x78).
    /// </summary>
    public class SaveGame
    {
        public static string SaveDirectory = "";
        public static string SaveName = "fixture_1";
        public static string Payload = "<day>1</day>";
        public static int SaveCompletions;
        public static int ZlibLoads;

        public string LoadedRoot = "";
        public bool LoadedWithZlib;

        public static IEnumerator<int> getSaveEnumerator()
        {
            yield return 1;
            string text = SaveName;
            string path = Path.Combine(SaveDirectory, text + Path.DirectorySeparatorChar);
            string finalFarmerPath = Path.Combine(path, "SaveGameInfo");
            string finalDataPath = Path.Combine(path, text);
            string tempFarmerPath = finalFarmerPath + "_STARDEWVALLEYSAVETMP";
            string tempDataPath = finalDataPath + "_STARDEWVALLEYSAVETMP";
            Directory.CreateDirectory(path);
            Stream fstream = null;
            try
            {
                fstream = File.Open(tempDataPath, FileMode.Create);
            }
            catch (IOException)
            {
                if (fstream != null)
                {
                    fstream.Close();
                    fstream.Dispose();
                }

                yield break;
            }

            MemoryStream mstream1 = new MemoryStream(1024);
            yield return 2;
            XmlWriterSettings settings = new XmlWriterSettings
            {
                CloseOutput = false,
            };
            XmlWriter xmlWriter = XmlWriter.Create(mstream1, settings);
            xmlWriter.WriteStartDocument();
            xmlWriter.WriteStartElement("SaveGame");
            xmlWriter.WriteElementString("payload", Payload);
            xmlWriter.WriteEndDocument();
            xmlWriter.Flush();
            xmlWriter.Close();
            mstream1.Close();
            byte[] buffer1 = mstream1.ToArray();
            yield return 2;
            fstream.Write(buffer1, 0, buffer1.Length);
            fstream.Close();
            try
            {
                fstream = File.Open(tempFarmerPath, FileMode.Create);
            }
            catch (IOException)
            {
                fstream?.Close();
                yield break;
            }

            Stream stream = fstream;
            XmlWriter xmlWriter2 = XmlWriter.Create(stream, settings);
            xmlWriter2.WriteStartDocument();
            xmlWriter2.WriteStartElement("Farmer");
            xmlWriter2.WriteElementString("name", "fixture");
            xmlWriter2.WriteEndDocument();
            xmlWriter2.Flush();
            xmlWriter2.Close();
            stream.Close();
            fstream.Close();
            yield return 2;
            LegacyShims.MoveFileWithOverwrite(tempDataPath, finalDataPath);
            LegacyShims.MoveFileWithOverwrite(tempFarmerPath, finalFarmerPath);
            SaveCompletions++;
            yield return 100;
        }

        public static SaveGame TryReadSaveFile(string file, string fileNameSuffix, out string error)
        {
            string text = Path.Combine(SaveDirectory, file, file + fileNameSuffix);
            if (!File.Exists(text))
            {
                error = "File does not exist";
                return null;
            }

            Stream stream = new MemoryStream(File.ReadAllBytes(text), writable: false);
            byte b = (byte)stream.ReadByte();
            stream.Position--;
            if (b == 120)
            {
                ZlibLoads++;
                stream = new ZlibStream(stream, CompressionMode.Decompress);
            }

            try
            {
                error = null;
                var document = new XmlDocument();
                document.Load(stream);
                return new SaveGame
                {
                    LoadedRoot = document.DocumentElement?.Name ?? "",
                    LoadedWithZlib = b == 120,
                };
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
            finally
            {
                stream.Dispose();
            }
        }
    }
}
