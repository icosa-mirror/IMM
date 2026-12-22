using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SharpQuill
{
  public class Gallery
  {
    internal Newtonsoft.Json.Linq.JObject Source { get; set; }
    public Thumbnails Thumbnails { get; set; }
    public List<Picture> Pictures { get; set; } = new List<Picture>();
  }
}
