namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// A .NET stream as the Java <c>InputStream</c> that Android's WebView reads. The ready-made adapter of .NET for Android does
/// not know "skip": it reads and throws the bytes away. The WebView skips to the start of a range that way (a video that
/// jumps to the end of a 300 MB file would read the whole file). Here <c>Skip</c> is a <c>Seek</c>, which costs nothing
/// (see <see cref="PhotoLibrary.UI.Connect.FileBodyStream"/>), and <c>Available</c> is what is left to read.
/// Any failure (the network was cut, the page stopped reading) is thrown as a Java <c>IOException</c>: the WebView treats that
/// as "this file did not load". A .NET exception that escapes into the WebView's native code would crash the whole app.
/// </summary>
internal sealed class FileInputStream(Stream stream) : Java.IO.InputStream
{
    public override int Read()
    {
        try
        {
            var one = new byte[1];
            return stream.Read(one, 0, 1) == 0 ? -1 : one[0];
        }
        catch (Exception exception)
        {
            throw new Java.IO.IOException(exception.Message);
        }
    }

    public override int Read(byte[]? buffer, int offset, int length)
    {
        try
        {
            if (length == 0)
            {
                return 0;
            }

            var read = stream.Read(buffer!, offset, length);
            return read <= 0 ? -1 : read; // Java says "end of the file" with -1
        }
        catch (Exception exception)
        {
            throw new Java.IO.IOException(exception.Message);
        }
    }

    public override long Skip(long byteCount)
    {
        try
        {
            if (byteCount <= 0)
            {
                return 0;
            }

            if (!stream.CanSeek)
            {
                // A body that cannot seek (an error answer): read and throw away, like Java's own default.
                var skipped = 0L;
                var scratch = new byte[4096];
                while (skipped < byteCount)
                {
                    var read = stream.Read(scratch, 0, (int)Math.Min(scratch.Length, byteCount - skipped));
                    if (read <= 0)
                    {
                        break;
                    }

                    skipped += read;
                }

                return skipped;
            }

            var before = stream.Position;
            stream.Seek(byteCount, SeekOrigin.Current);
            return stream.Position - before;
        }
        catch (Exception exception)
        {
            throw new Java.IO.IOException(exception.Message);
        }
    }

    public override int Available()
    {
        try
        {
            return stream.CanSeek ? (int)Math.Clamp(stream.Length - stream.Position, 0, int.MaxValue) : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public override void Close()
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception)
        {
            // Nothing left to close.
        }

        base.Close();
    }
}
