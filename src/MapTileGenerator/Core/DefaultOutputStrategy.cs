using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MapTileGenerator.Core
{
    /// <summary>
    /// 默认的瓦片输出方式：以文件方式存储；
    /// </summary>
    public class DefaultOutputStrategy : ITileOutputStrategy
    {
        protected string _rootPath;
        protected IDictionary<string, string> _zoomFolderDic = new Dictionary<string, string>();
        protected IDictionary<string,string> _zoomAndXFolderDic = new Dictionary<string, string>();

        public DefaultOutputStrategy()
        {
            
        }

        #region ITileOutputStrategy 成员

        public void Init(string rootPath)
        {
            _rootPath = rootPath;
        }

        public void Write(Stream input, OutputTile outputTile)
        {
            string filePath = BuildTilePath(outputTile);
            using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                input.CopyTo(fs);
            }
        }

        private readonly object _folderLock = new object();

        protected virtual string BuildTilePath(OutputTile outputTile)
        {
            string zoomFolder;
            string zoomXFolder;
            string zoomXKey = outputTile.Zoom + "_" + outputTile.X;
            lock (_folderLock)
            {
                if (!_zoomFolderDic.TryGetValue(outputTile.Zoom, out zoomFolder))
                {
                    zoomFolder = Path.Combine(_rootPath, outputTile.Zoom);
                    Directory.CreateDirectory(zoomFolder);
                    _zoomFolderDic[outputTile.Zoom] = zoomFolder;
                }

                if (!_zoomAndXFolderDic.TryGetValue(zoomXKey, out zoomXFolder))
                {
                    zoomXFolder = Path.Combine(zoomFolder, outputTile.X);
                    Directory.CreateDirectory(zoomXFolder);
                    _zoomAndXFolderDic[zoomXKey] = zoomXFolder;
                }
            }

            return Path.Combine(zoomXFolder, outputTile.Y + ".png");
        }
        #endregion
    }
}
