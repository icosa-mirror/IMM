using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SharpQuill
{
  // Used for the Gallery.
  public class Picture
  {
    // A gallery entry may contain multiple planes. Keep its complete record
    // when relocating it, including depth data and projection metadata.
    internal Newtonsoft.Json.Linq.JObject Source { get; set; }
    internal long NextOffset { get; set; }
    public byte[] Payload { get; set; }
    public PictureType Type { get; set; }
    public long DataFileOffset { get; set; }
    public PictureMetadata Metadata { get; set; }
  }
}
