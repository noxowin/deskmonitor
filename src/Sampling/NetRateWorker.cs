using System;
using System.Net.NetworkInformation;
using System.Threading;

namespace deskmonitor
{
    // One worker per SystemSampler. Selection, counters and both history queues
    // stay on this thread. Only the newest requested adapter can publish.
    internal sealed class NetRateWorker
    {
        internal sealed class Result
        {
            internal readonly (long Up, long Down, string Name, long[] UpHistory, long[] DownHistory) Rates;
            internal readonly NetworkInterface Adapter;
            internal Result(NetSampler sampler, string id)
            {
                Rates = sampler.Sample(id);
                Adapter = sampler.CurrentAdapter;
            }
        }

        private readonly object _gate = new();
        private readonly Func<NetworkInterface[]> _enumerate;
        private Thread _thread;
        private bool _stop, _pending, _enabled;
        private string _id;
        private int _generation;
        private long _request, _completed;
        private Result _latest;

        internal NetRateWorker(Func<NetworkInterface[]> enumerate) => _enumerate = enumerate;

        internal void Request(string id, bool enabled)
        {
            lock (_gate)
            {
                if (_stop) return;
                if (enabled != _enabled || id != _id)
                {
                    _generation++;
                    _id = id;
                    _enabled = enabled;
                    _latest = null;
                }
                _pending = enabled;
                if (!enabled) return;
                if (_thread == null)
                {
                    _thread = new Thread(Run) { Name = "NetRateWorker", IsBackground = true };
                    _thread.Start();
                }
                _request++;
                Monitor.PulseAll(_gate);
            }
        }

        internal Result Read(string id)
        {
            lock (_gate)
            {
                if (_enabled && id == _id && _completed != _request && !_stop) Monitor.Wait(_gate, 3);
                return _enabled && id == _id && !_stop ? _latest : null;
            }
        }

        private void Run()
        {
            int previous = -1;
            NetSampler sampler = null;
            while (true)
            {
                int generation;
                string id;
                long request;
                lock (_gate)
                {
                    while (!_stop && !_pending) Monitor.Wait(_gate);
                    if (_stop) return;
                    _pending = false;
                    generation = _generation;
                    request = _request;
                    id = _id;
                }
                Result result = null;
                try
                {
                    if (previous != generation) sampler = new NetSampler(_enumerate);
                    previous = generation;
                    result = new Result(sampler, id);
                }
                catch (Exception ex)
                {
                    previous = -1;
                    Logger.WarnOnce("net-rate-worker", "网卡查询失败，将重新选择", ex);
                }
                lock (_gate)
                {
                    if (_stop) return;
                    if (generation != _generation) continue;
                    _latest = result;
                    _completed = request;
                    Monitor.PulseAll(_gate);
                }
            }
        }

        internal bool Shutdown()
        {
            lock (_gate)
            {
                _stop = true;
                Monitor.PulseAll(_gate);
            }
            return _thread == null || _thread.Join(500);
        }
    }
}
