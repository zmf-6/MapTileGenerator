using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MapTileGenerator.Core
{
    public class TileGenerator : IDisposable
    {
        private ITileOutputStrategy _outputStrategy = null;
        private ITileLoadStrategy _tileLoadStrategy = new HttpTileLoadStrategy();
        private ISourceProvider _source = null;
        private FailTilesOutputStrategy _failsStrategy = new FailTilesOutputStrategy();
        private QueueTaskWorker<TileCoordWrap> _worker = null;
        private MapConfig _mapConfig = null;
        private LimitedQueue<TileCoord> _lastTiles = null;

        public EventHandler<TileCoord> TileLoaded;
        public EventHandler<string> Finished;

        public TileGenerator(MapConfig config)
        {
            _mapConfig = config;
            _source = ProviderFactory.CreateSourceProvider(config);
            _outputStrategy = ProviderFactory.CreateOutputStrategy(config);
            _outputStrategy.Init(config.SavePath);
            _worker = new Core.QueueTaskWorker<TileCoordWrap>(config.RunThreadCount, GetTile, true);
            _totalTile = _source.TileGrid.TotalTile;
            _lastTiles = new Core.LimitedQueue<Core.TileCoord>(config.RunThreadCount);
            _successTileIndex = config.Result.SuccessTiles;
            _currTileIndex = config.Result.LastTileIndex;
        }

        private int _successTileIndex = 0;
        private int _failRetrySuccessIndex = 0;
        private int _failRetryIndex = 0;
        private int _currTileIndex = 0;

        // 本轮枚举/处理的瓦片计数，用于判断本次运行是否全部完成（不依赖 TotalTile 的绝对值）
        private int _queuedTileCount = 0;
        private int _processedTileCount = 0;
        private volatile bool _enumerationCompleted = false;
        private volatile bool _finishedRaised = false;
        private TileCoord _lastEnumeratedTile = null;
        public int SuccessTile
        {
            get
            {
                return _successTileIndex;
            }
        }

        private double _totalTile;
        public double TotalTile
        {
            get
            {
                return _totalTile;
            }
        }

        public int FailTiles
        {
            get
            {
                return _failsStrategy.Count;
            }
        }


        public void Start()
        {
            if (_mapConfig.Result == null)
            {
                _mapConfig.Result = new MapResult();
            }

            int currentTotal = (int)_totalTile;
            TileCoord beginTile = _mapConfig.Result.LastTile;
            // 配置（范围/级别）变化后旧的续传点失效，忽略之
            if (beginTile != null && _mapConfig.Result.TotalTiles != 0 && _mapConfig.Result.TotalTiles != currentTotal)
            {
                beginTile = null;
            }

            // 上次已经全部下载完成（无失败），本次直接跳过，不重复下载
            bool alreadyCompleted = _mapConfig.Result.TotalTiles == currentTotal
                                    && currentTotal > 0
                                    && _mapConfig.Result.SuccessTiles >= currentTotal
                                    && _mapConfig.Result.FailTiles == 0
                                    && (beginTile == null || beginTile.Index >= currentTotal);
            if (alreadyCompleted)
            {
                _successTileIndex = currentTotal;
                _enumerationCompleted = true;
                _finishedRaised = true;
                Task.Run(() =>
                {
                    OnFinished(string.Format("该范围瓦片上次已全部下载完成（{0}/{0}），无需重新下载。若需重新下载请删除 mapConfig.json 中的 result 字段。", currentTotal));
                });
                return;
            }

            _mapConfig.Result.TotalTiles = currentTotal;
            if (beginTile == null)
            {
                _successTileIndex = 0;
                _mapConfig.Result.LastTile = null;
                _mapConfig.Result.LastTileIndex = 0;
            }

            _queuedTileCount = 0;
            _processedTileCount = 0;
            _enumerationCompleted = false;
            _finishedRaised = false;
            _lastEnumeratedTile = null;

            if (_worker != null)
            {
                _worker.Start();
            }
            //重试失败的瓦片；
            TryDoFails();

            bool firstTile = true;
            //从上次记录的瓦片开始下载瓦片（没有续传点时从第一张开始）
            _source.EnumerateTileRange(beginTile,
               (tile) =>
               {
                   _lastEnumeratedTile = tile;
                   if (firstTile)
                   {
                       firstTile = false;
                       // 续传时把之前已完成的瓦片数补上，便于进度显示
                       Interlocked.Exchange(ref _successTileIndex,
                           Math.Max(0, (int)Math.Min(tile.Index - 1, _totalTile)));
                   }
                   Interlocked.Increment(ref _queuedTileCount);
                   _worker.TryQueue(new TileCoordWrap
                   {
                       Tile = tile,
                       OnSuccess = (tile1) =>
                       {
                           Interlocked.Increment(ref _successTileIndex);
                           Task.Run(() =>
                           {
                               OnTileLoaded(tile1);
                           });
                       },
                       OnFailed = (tile1, ex) =>
                       {
                           _failsStrategy.Insert(tile1);
                           Console.WriteLine(string.Format("Tile : zoom ：  {0} x： {1} y ：{2}，有异常：{3}", tile1.Zoom, tile1.X,
                                                    tile1.Y, ex.Message));
                       },
                       OnFinally = (tile2) =>
                       {
                           Interlocked.Increment(ref _processedTileCount);
                           TryNotifyFinished();
                       }
                   });
               });

            _enumerationCompleted = true;
            TryNotifyFinished();
        }

        private void TryNotifyFinished()
        {
            if (_finishedRaised || !_enumerationCompleted)
            {
                return;
            }
            lock (this)
            {
                if (_finishedRaised || !_enumerationCompleted)
                {
                    return;
                }
                if (Volatile.Read(ref _processedTileCount) < Volatile.Read(ref _queuedTileCount))
                {
                    return;
                }
                _finishedRaised = true;
            }
            Task.Run(() =>
            {
                var msg = string.Format("瓦片下载完成... 本次处理：{0}/{1}，失败：{2}!",
                    _processedTileCount, _queuedTileCount, FailTiles);
                OnFinished(msg);
            });
        }

        public void RetryFails()
        {
            _currTileIndex = 0;
            TryDoFails();
        }

        public void Close()
        {
            if (_mapConfig.Result == null)
            {
                _mapConfig.Result = new MapResult();
            }

            if (_finishedRaised)
            {
                // 本次已全部处理完：记录最后一张作为“已完成”标记，下次启动直接跳过
                if (_lastEnumeratedTile != null)
                {
                    _mapConfig.Result.LastTile = _lastEnumeratedTile;
                }
                _mapConfig.Result.LastTileIndex = _mapConfig.Result.LastTile != null ? _mapConfig.Result.LastTile.Index : 0;
            }
            else if (_lastTiles.Count > 0)
            {
                var min = _lastTiles.Min(tile => tile.Index);
                var minTile = _lastTiles.Where(tile => tile.Index == min).ToList();

                if (minTile != null && minTile.Count > 0)
                {
                    _mapConfig.Result.LastTile = minTile[0];
                }
            }
            _mapConfig.Result.TotalTiles = (int)_totalTile;
            _mapConfig.Result.SuccessTiles = SuccessTile;
            _mapConfig.Result.FailTiles = FailTiles;
            _mapConfig.Result.LastTileIndex = _mapConfig.Result.LastTile != null ? _mapConfig.Result.LastTile.Index : _currTileIndex;

            _mapConfig.Save();

            if (_worker != null)
            {
                _worker.Close();
            }
        }

        #region IDisposable 成员

        public void Dispose()
        {
            Close();
        }

        #endregion

        protected virtual void OnTileLoaded(TileCoord tileCoord)
        {            
            if (this.TileLoaded != null)
            {
                TileLoaded(this, tileCoord);
            }
        }

        protected virtual void OnFinished(string msg)
        {
            this.Finished?.Invoke(this, msg);
        }

        protected virtual void GetTile(TileCoordWrap tileWrap)
        {
            try
            {                
                string url = _source.GetRequestUrl(tileWrap.Tile);
                Interlocked.Increment(ref _currTileIndex);
                if (tileWrap.TrackProgress)
                {
                    lock (_lastTiles)
                    {
                        _lastTiles.Enqueue(tileWrap.Tile);//记录最后一次Tile，下次执行时继续。
                    }
                }
                using (Stream stream = _tileLoadStrategy.GetTile(url,_mapConfig.Timeout))
                {
                    _outputStrategy.Write(stream, _source.GetOutputTile(tileWrap.Tile, _mapConfig.OffsetZoom));
                    tileWrap.OnSuccess.Invoke(tileWrap.Tile);                    
                }
            }
            catch (Exception ex)
            {
                tileWrap.OnFailed.Invoke(tileWrap.Tile, ex);
            }
            finally
            {
                tileWrap.OnFinally.Invoke(tileWrap.Tile);
            }
        }

        private void TryDoFails()
        {
            string failsDb = Path.Combine(_mapConfig.SavePath, FailTilesOutputStrategy.FILENAME);
            var failTiles = _failsStrategy.Load(failsDb);
            if (failTiles != null)
            {
                foreach (TileCoord failTile in failTiles)
                {
                    _worker.TryQueue(new TileCoordWrap
                    {
                        Tile = failTile,
                        TrackProgress = false, // 失败重试的瓦片不参与续传点记录，避免把进度拉回很早的位置
                        OnSuccess = (tile) =>
                        {
                            _failsStrategy.Delete(tile);
                            Interlocked.Increment(ref _failRetrySuccessIndex);
                            Task.Run(() =>
                            {
                                OnTileLoaded(tile);
                            });
                        },
                        OnFailed = (tile1, ex) =>
                        {
                            Console.WriteLine(string.Format("Tile : zoom ：  {0} x： {1} y ：{2}，有异常：{3}", tile1.Zoom, tile1.X,
                                                   tile1.Y, ex.Message));
                        },////重试错误瓦片再次发生错误，不用记录；
                        OnFinally = (tile2) =>
                        {
                            Interlocked.Increment(ref _failRetryIndex);
                        }
                    });
                }
            }
        }
    }

    public class TileCoordWrap
    {
        public TileCoord Tile;
        public bool TrackProgress = true;
        public Action<TileCoord> OnSuccess = null;
        public Action<TileCoord,Exception> OnFailed = null;
        public Action<TileCoord> OnFinally = null;
    }
}
