using System;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    internal sealed class TokenBucket
    {
        readonly double _capacity;
        readonly double _refillPerMs;
        double _tokens;
        long _lastMs;

        public TokenBucket(double capacity, double refillPerSecond, long nowMs)
        {
            _capacity = capacity;
            _refillPerMs = refillPerSecond / 1000.0;
            _tokens = capacity;
            _lastMs = nowMs;
        }

        public bool TryTake(long nowMs)
        {
            Refill(nowMs);
            if (_tokens < 1) return false;
            _tokens -= 1;
            return true;
        }

        /// <summary>True quando o balde encheu de novo, sinal de que o dono ficou parado e pode ser esquecido.</summary>
        public bool IsFull(long nowMs)
        {
            Refill(nowMs);
            return _tokens >= _capacity;
        }

        void Refill(long nowMs)
        {
            if (nowMs <= _lastMs) return;
            _tokens = Math.Min(_capacity, _tokens + (nowMs - _lastMs) * _refillPerMs);
            _lastMs = nowMs;
        }
    }
}
