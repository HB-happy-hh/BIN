using System.Windows;
using QuickTranslate;

int count = 0;
void Check(bool condition, string label)
{
    if(!condition) throw new InvalidOperationException(label);
    count++;
}

foreach (var scale in new[] { 1.5, 1.25, 1.0 })
{
    Rect R(double x,double y,double w) => new Rect(x*scale,y*scale,w*scale,18*scale);
    Point P(double x,double y) => new Point(x*scale,y*scale);
    Rect[] para = [R(120,200,685), R(120,230,673), R(120,260,216)];
    var start = P(121,209);
    var end = P(335,269);
    SelectionSnapshot? Drag(Point? from,Point to,Rect[] rects,string text="A sample paragraph ends here.")
        => SelectionText.Create(1,2,"fixture",text,false,rects,to,scale,from);
    Check(Drag(start,end,para)?.Anchor==para[^1], "inside last line");
    Check(Drag(start,P(675,269),para)?.Anchor==para[^1], "release on last-line whitespace must anchor on last line, not previous");
    // 36 DIP below the previous row, 6 DIP below the selected final row.
    Check(Drag(start,P(675,284),para)?.Anchor==para[^1], "valid drag across short last line");
    Check(Drag(start,P(605,210),[R(120,200,200)])!=null, "valid trailing whitespace with start evidence");
    Check(Drag(end,P(55,209),para)?.Anchor==para[0], "reverse drag into leading whitespace");
    Check(Drag(null,P(675,284),para)==null, "no down point must not broaden matching");
    Check(Drag(P(900,100),P(675,284),para)==null, "unrelated start must reject distant selection");
    Check(Drag(start,P(675,480),para)==null, "distant row must not match");
    Check(Drag(start,P(675,275),para,"123")==null, "number filtering");
    Check(Drag(start,P(675,275),para,"仅中文")==null, "Chinese filtering");
    Check(Drag(start,P(675,275),[])==null, "invalid bounds");
}
Console.WriteLine($"Passed {count} Chrome drag checks.");
