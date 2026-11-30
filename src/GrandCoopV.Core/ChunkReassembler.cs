using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace GrandCoopV.Core
{
    public sealed class ChunkReassembler
    {
        private sealed class PendingBuffer
        {
            public string Key;
            public string ExpectedHash;
            public int TotalBytes;
            public int TotalChunks;
            public byte[][] Chunks;
            public int ReceivedCount;
            public DateTime CreatedUtc;
        }

        private readonly int _maxTotalBytes;
        private readonly int _maxChunks;
        private readonly int _maxConcurrentBuffers;
        private readonly TimeSpan _expiry;
        private readonly Dictionary<string, PendingBuffer> _buffers =
            new Dictionary<string, PendingBuffer>(StringComparer.OrdinalIgnoreCase);

        public ChunkReassembler(
            int maxTotalBytes = 16 * 1024 * 1024,
            int maxChunks = 1024,
            int maxConcurrentBuffers = 8,
            int expirySeconds = 60)
        {
            _maxTotalBytes = maxTotalBytes;
            _maxChunks = maxChunks;
            _maxConcurrentBuffers = maxConcurrentBuffers;
            _expiry = TimeSpan.FromSeconds(expirySeconds);
        }

        public static string ComputeShortSha256Upper(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(data ?? Array.Empty<byte>());
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8 && i < digest.Length; i++)
                {
                    sb.Append(digest[i].ToString("X2"));
                }
                return sb.ToString();
            }
        }

        public bool AddChunk(
            string key,
            int totalBytes,
            int chunkIndex,
            int totalChunks,
            byte[] chunkData,
            string expectedShortSha256,
            DateTime nowUtc,
            out byte[] assembled)
        {
            assembled = null;
            if (string.IsNullOrWhiteSpace(key)) return false;
            if (totalBytes < 0 || totalBytes > _maxTotalBytes) return false;
            if (totalChunks <= 0 || totalChunks > _maxChunks) return false;
            if (chunkIndex < 0 || chunkIndex >= totalChunks) return false;
            if (chunkData == null || chunkData.Length == 0) return false;

            PruneExpired(nowUtc);

            if (!_buffers.TryGetValue(key, out PendingBuffer buf) ||
                buf.TotalBytes != totalBytes ||
                buf.TotalChunks != totalChunks)
            {
                if (_buffers.Count >= _maxConcurrentBuffers && !_buffers.ContainsKey(key))
                {
                    _buffers.Clear();
                }

                buf = new PendingBuffer
                {
                    Key = key,
                    ExpectedHash = expectedShortSha256 ?? string.Empty,
                    TotalBytes = totalBytes,
                    TotalChunks = totalChunks,
                    Chunks = new byte[totalChunks][],
                    ReceivedCount = 0,
                    CreatedUtc = nowUtc
                };
                _buffers[key] = buf;
            }

            if (buf.Chunks[chunkIndex] == null)
            {
                buf.Chunks[chunkIndex] = chunkData;
                buf.ReceivedCount++;
            }

            if (buf.ReceivedCount < buf.TotalChunks)
                return false;

            _buffers.Remove(key);

            int actualTotal = 0;
            for (int i = 0; i < buf.TotalChunks; i++)
            {
                byte[] part = buf.Chunks[i];
                if (part == null) return false;
                actualTotal += part.Length;
                if (actualTotal > _maxTotalBytes) return false;
            }
            if (buf.TotalBytes > 0 && actualTotal != buf.TotalBytes)
                return false;

            byte[] output = new byte[actualTotal];
            int offset = 0;
            for (int i = 0; i < buf.TotalChunks; i++)
            {
                byte[] part = buf.Chunks[i];
                Buffer.BlockCopy(part, 0, output, offset, part.Length);
                offset += part.Length;
            }

            if (!string.IsNullOrEmpty(buf.ExpectedHash))
            {
                string computed = ComputeShortSha256Upper(output);
                if (!string.Equals(computed, buf.ExpectedHash, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            assembled = output;
            return true;
        }

        public void Clear()
        {
            _buffers.Clear();
        }

        private void PruneExpired(DateTime nowUtc)
        {
            if (_buffers.Count == 0) return;
            List<string> expired = null;
            foreach (var kv in _buffers)
            {
                if (nowUtc - kv.Value.CreatedUtc > _expiry)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(kv.Key);
                }
            }
            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++) _buffers.Remove(expired[i]);
            }
        }
    }
}
