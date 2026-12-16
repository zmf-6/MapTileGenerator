using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MapTileGenerator.Core
{
    /// <summary>
    /// 较通用的，基于TMS规则的XYZ瓦片下载
    /// </summary>
    public class TmsSourceProvider : ISourceProvider
    {
        protected ITileGrid _tileGrid = null;
        protected string _url = null;        
        protected int _offsetZoom = 0;
        protected IDictionary<string, object> _paras = null;

        public TmsSourceProvider(MapConfig config)
        {
            var tileSize = new Size(config.TileSize);
            var extent = new Extent(config.Extent);
            Coordinate origin = origin = new Coordinate(config.Origin);

            _tileGrid = CreateTileGrid(config.Resolutions, extent, origin, tileSize);
            _url = config.Url;
            _paras = config.UrlParas;
            _offsetZoom = config.OffsetZoom;
        }

        public ITileGrid TileGrid
        {
            get
            {
                return _tileGrid;
            }
        }

        public virtual string GetRequestUrl(TileCoord tileCoord)
        {
            //http://webrd01.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x=" + x + "&y=" + y + "&z=" + z
            string url = this._url;
            url = url.Replace("{z}", (_offsetZoom + tileCoord.Zoom).ToString());
            url = url.Replace("{x}", Math.Abs(tileCoord.X).ToString());
            url = url.Replace("{y}", Math.Abs(tileCoord.Y).ToString());
            return url;
        }

        public virtual void EnumerateTileRange(TileCoord beginTile/*为了实现续载功能，从上次失败的点开始继续*/,
                                    Action<TileCoord> getTileCallback)
        {
            List<Extent> fullTileRange = _tileGrid.TileRanges;

            // 续载：按完整枚举顺序重新走一遍，跳过 beginTile 之前的瓦片，
            // 从 beginTile（包含）开始输出，保证后续所有级别/列都能覆盖到。
            if (!EnumerateFrom(fullTileRange, beginTile, getTileCallback) && beginTile != null)
            {
                // 续传起点不在当前范围内（配置被改过），退化为全量枚举
                EnumerateFrom(fullTileRange, null, getTileCallback);
            }
        }

        private bool EnumerateFrom(List<Extent> fullTileRange, TileCoord beginTile, Action<TileCoord> getTileCallback)
        {
            bool started = beginTile == null;
            int index = 0;
            for (int z = 0; z < fullTileRange.Count; z++)
            {
                double maxX = fullTileRange[z].MaxX;
                double maxY = fullTileRange[z].MaxY;
                for (double x = fullTileRange[z].MinX; x <= maxX; ++x)
                {
                    for (double y = fullTileRange[z].MinY; y <= maxY; ++y)
                    {
                        ++index;
                        if (!started)
                        {
                            if (beginTile.Zoom == z &&
                                Math.Abs(beginTile.X - x) < 1e-6 &&
                                Math.Abs(beginTile.Y - y) < 1e-6)
                            {
                                started = true;
                            }
                            else
                            {
                                continue;
                            }
                        }
                        getTileCallback(new TileCoord(z, x, y, index));
                    }
                }
            }
            return started;
        }

        public virtual OutputTile GetOutputTile(TileCoord input, int zoomOffset)
        {
            double x = input.X,
                        y = input.Y;
            if (input.X < 0)
            {
                x = Math.Abs(input.X);
            }
            if (input.Y < 0)
            {
                y = Math.Abs(input.Y);
            }
            return new OutputTile((input.Zoom + zoomOffset).ToString(), x.ToString(), y.ToString());
        }

        protected virtual ITileGrid CreateTileGrid(double[] resolutions, Extent extent, Coordinate origin, Size tileSize)
        {
            return new TmsTileGrid(resolutions, extent, origin, tileSize);
        }
    }
}
