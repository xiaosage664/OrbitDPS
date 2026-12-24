$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @('System.Drawing.Common','System.Drawing.Primitives','System.ComponentModel.Primitives','System.Private.Windows.Core','System.Private.Windows.GdiPlus') -TypeDefinition @"
using System;
using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
public static class OrbitMark {
  public static void Draw(string target) {
    int[] sizes={16,20,24,32,40,48,64,128,256};
    using var output=new BinaryWriter(File.Create(target));
    output.Write((short)0); output.Write((short)1); output.Write((short)sizes.Length);
    int offset=6+sizes.Length*16;
    foreach(int n in sizes) {
      int length=40+4*n*n+4*((n+31)/32)*n;
      output.Write((byte)n);output.Write((byte)n);output.Write((short)0);
      output.Write((short)1);output.Write((short)32);output.Write(length);output.Write(offset);
      offset+=length;
    }
    foreach(int n in sizes) {
      using var bmp=new Bitmap(n,n);
      using var g=Graphics.FromImage(bmp);
      g.SmoothingMode=SmoothingMode.AntiAlias;
      g.ScaleTransform(n/256f,n/256f);
      using var back=new GraphicsPath();
      back.AddArc(6,6,96,96,180,90);back.AddArc(154,6,96,96,270,90);
      back.AddArc(154,154,96,96,0,90);back.AddArc(6,154,96,96,90,90);back.CloseFigure();
      using var bg=new LinearGradientBrush(new Point(32,0), new Point(203,256),Color.FromArgb(36,64,97),Color.FromArgb(9,17,32));
      g.FillPath(bg,back);
      using var outline=new Pen(Color.FromArgb(76,113,161),4);
      g.DrawPath(outline,back);
      using var ice=new LinearGradientBrush(new Point(60,62),new Point(65,196),Color.FromArgb(194,227,255),Color.FromArgb(86,153,255));
      using var aqua=new LinearGradientBrush(new Point(60,62),new Point(65,196),Color.FromArgb(111,242,219),Color.FromArgb(90,182,255));
      foreach(int x in new[]{48,114})
        g.FillPolygon(x==48 ? ice : aqua,new[]{new Point(x,192),new Point(x+63,64),new Point(x+96,64),new Point(x+33,192)});
      if(n==256)bmp.Save(Path.ChangeExtension(target,"png"), System.Drawing.Imaging.ImageFormat.Png);
      output.Write(40);output.Write(n);output.Write(n*2);output.Write((short)1);output.Write((short)32);
      output.Write(new byte[24]);
      for(int y=n-1;y>=0;y--)for(int x=0;x<n;x++)output.Write(bmp.GetPixel(x,y).ToArgb());
      output.Write(new byte[4*((n+31)/32)*n]);
    }
  }
}
"@
[OrbitMark]::Draw((Join-Path $PSScriptRoot 'Orbit.ico'))
