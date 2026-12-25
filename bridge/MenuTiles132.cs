using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
internal static unsafe partial class Program
{
    private sealed partial class UpgradesOverlay
    {
        // Pimax: one image rectangle per swapchain in an EndFrame. The source
        // bitmap already has the destination byte order, including RGBA devices.
        private readonly Tile[] tiles = Enumerable.Range(0,10).Select(_=>new Tile()).ToArray();
        private int artVersion;
        private sealed class Tile : IDisposable
        {
            public VrQuadTexture Chain;
            public Rectangle Bounds;
            public int Revision=-1;
            public Bitmap Staging;
            public void Dispose(){
                Chain?.Dispose(); Chain=null;
                Staging?.Dispose(); Staging=null;
                Revision=-1;
            }
        }
        private static int Px(int pixel)=>pixel;
        private static Rectangle TileRect(MenuSection s) => Rectangle.FromLTRB(
            Px(s.Start),Px(s.Top),Px(s.Start+s.Pixels),Px(s.Top+s.Rows));
        private static void DrawTile(Bitmap art,Bitmap staging,Rectangle rect,Region mask)
        {
            using var g=Graphics.FromImage(staging);
            g.CompositingMode=CompositingMode.SourceCopy;
            g.DrawImageUnscaled(art,-rect.Left,-rect.Top);
            if(mask==null)return;
            using var t=new Matrix(1f,0,0,1f,-rect.Left,-rect.Top);
            using var cut=mask.Clone();
            cut.Transform(t);
            g.SetClip(cut,CombineMode.Replace);
            g.FillRectangle(Brushes.Transparent,0,0,staging.Width,staging.Height);
        }
        private Quad PlaceTile(nint space,int i,int eye,Region mask,nint gpu=0)
        {
            var section=sections[i];
            var r=TileRect(section);
            var tile=tiles[eye*5+i];
            if(tile.Chain==null||tile.Bounds.Size!=r.Size){
                tile.Dispose();
                tile.Chain=new VrQuadTexture(instance,session,context,r.Width,r.Height);
                if(tile.Chain.UsesRgba!=menuTexture.UsesRgba)throw new InvalidOperationException("Menu format changed");
                tile.Staging=new Bitmap(r.Width,r.Height,PixelFormat.Format32bppArgb);
            }
            if(gpu!=0){
                tile.Chain.UploadCrop(gpu,r);
                tile.Bounds=r;tile.Revision=-1;
                return tile.Chain.Place(space,section.Pose,section.Width,section.Height);
            }
            bool cut=mask!=null&&mask.IsVisible(section.Bounds);
            if(cut||tile.Revision!=artVersion||tile.Bounds!=r){
                DrawTile(weaponArt,tile.Staging,r,cut?mask:null);
                tile.Chain.UploadFormattedBitmap(tile.Staging);
                tile.Bounds=r;tile.Revision=cut?-1:artVersion;
            }
            return tile.Chain.Place(space,section.Pose,section.Width,section.Height);
        }
        internal static void CheckRaster132()
        {
            var section=new MenuSection(new Pose{Qw=1},745,280,.4f,.3f,110,210);
            var r=TileRect(section);
            using var image=new Bitmap(Px(Width),Px(Height),PixelFormat.Format32bppArgb);
            using(var g=Graphics.FromImage(image))g.Clear(Color.DarkCyan);
            using var cut=new Region(new Rectangle(800,150,20,20));
            using var staging=new Bitmap(r.Width,r.Height,PixelFormat.Format32bppArgb);
            DrawTile(image,staging,r,cut);
            if(staging.GetPixel(Px(810)-r.Left,Px(160)-r.Top).A!=0||staging.GetPixel(2,2).A!=255||
               r.Right!=Px(1025)||r.Bottom!=Px(320))throw new Exception("R3 mask or card bounds");
        }
    }
}
