// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

namespace JPSoftworks.Regedit.Controls.Conversation;

internal sealed record WorkingIndicatorMotion(int DurationMilliseconds, WorkingBlockFrame[][] Tracks)
{
    private const int RowClearPeriod = 1900;
    private static readonly (int Column, int Row)[] Pyramid = [(0, 0), (0, 1), (1, 1), (0, 2), (1, 2), (2, 2)];
    private static readonly DropTiming[] StaggeredDrops = [new(1170, 1330), new(945, 1155), new(745, 1005)];
    private static readonly DropTiming[] PairedDrops = [new(905, 1070), new(1100, 1320), new(745, 1070)];
    private static readonly DropTiming[] ReverseDrops = [new(745, 900), new(900, 1100), new(1040, 1310)];

    internal static WorkingIndicatorMotion Roll { get; } = new(
        2040, [
            .. Pyramid.Take(5).Select(cell => new WorkingBlockFrame[] { new(0, cell.Column, cell.Row) }),
            [
                new(0, 2, 2),
                new(290, 2, 2),
                new(540, 2, 1, -90),
                new(775, 2, 0, -180),
                new(1010, 2, 1, -270),
                new(1270, 2, 2, -360),
            ],
        ]);

    internal static WorkingIndicatorMotion RowClear { get; } = CreateRowClear(StaggeredDrops, PairedDrops, ReverseDrops);

    internal static WorkingIndicatorMotion RowClearStaggered { get; } = CreateRowClear(StaggeredDrops);

    internal static WorkingIndicatorMotion RowClearPaired { get; } = CreateRowClear(PairedDrops);

    internal static WorkingIndicatorMotion Ripple { get; }
        = new(1740, Pyramid.Select(cell => RippleBlock(cell.Column, cell.Row)).ToArray());

    private static WorkingIndicatorMotion CreateRowClear(params DropTiming[][] refills)
    {
        var tracks = new WorkingBlockFrame[Pyramid.Length][];
        for (var index = 0; index < Pyramid.Length; index++)
        {
            var (column, row) = Pyramid[index];
            var frames = new List<WorkingBlockFrame> { new(0, column, row) };
            for (var cycle = 0; cycle < refills.Length; cycle++)
            {
                var start = cycle * RowClearPeriod;
                if (row == 2)
                {
                    var clear = start + 310 + column * 36;
                    frames.Add(new(clear, column, row));
                    frames.Add(new(clear + 120, column, row, Opacity: 0));
                    frames.Add(new(clear + 130, column, -1, Opacity: 0));

                    var drop = refills[cycle][column];
                    AddFall(frames, start + drop.Start, start + drop.Landing, column, -1, column);
                    row = column;
                }
                else
                {
                    AddFall(frames, start + 550, start + 740, column, row, row + 1);
                    row++;
                }
            }

            tracks[index] = frames.ToArray();
        }

        return new WorkingIndicatorMotion(refills.Length * RowClearPeriod, tracks);
    }

    private static void AddFall(List<WorkingBlockFrame> frames, int start, int landing, int column, int fromRow, int toRow)
    {
        var duration = landing - start;
        var distance = toRow - fromRow;
        frames.Add(new(start, column, fromRow));
        frames.Add(new(start + duration / 2, column, fromRow + distance * 0.25));
        frames.Add(new(start + duration * 3 / 4, column, fromRow + distance * 0.5625));
        frames.Add(new(landing, column, toRow));
    }

    private static WorkingBlockFrame[] RippleBlock(int column, int row)
    {
        var start = 220 + 160 * (2 - row + column);
        var lift = row == 0 ? new WorkingBlockFrame(start + 120, column + 0.27, row) : new(start + 120, column, row - 0.27);
        return [new(0, column, row), new(start, column, row), lift, new(start + 280, column, row)];
    }

    private readonly record struct DropTiming(int Start, int Landing);
}

internal readonly record struct WorkingBlockFrame(int Milliseconds, double Column, double Row, double Rotation = 0, double Opacity = 1);

internal readonly record struct WorkingIndicatorGeometry(double BlockSize, double StrokeThickness)
{
    internal double CellStep => this.BlockSize + this.StrokeThickness;

    internal double Size => 2 * this.CellStep + this.BlockSize;

    internal double Coordinate(double cell) => cell * this.CellStep;

    internal static WorkingIndicatorGeometry AtScale(double scale)
    {
        var strokePixels = Math.Max(1, Math.Round(scale, MidpointRounding.AwayFromZero));
        var blockPixels = Math.Max(2 * strokePixels + 1, Math.Round(4 * scale, MidpointRounding.AwayFromZero));
        return new(blockPixels / scale, strokePixels / scale);
    }
}
