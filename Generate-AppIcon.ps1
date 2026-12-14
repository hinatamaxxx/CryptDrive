# Renders the CryptDrive Windows 11 Fluent icons (die-cut transparent silhouette, no square tile, no dark cartoon strokes):
#   Distinct Deep Indigo-Royal layered cloud + Emerald security shield with keyhole (distinct from OneDrive sky-blue)
#   CryptDrive.ico       app, Explorer and notification area
#   CryptDrive-sync.ico  notification area while uploading or downloading
#   CryptDrive-explorer.ico  CryptDrive's explorer window (taskbar, title): an indigo folder with the emerald shield and
#                            keyhole in the middle of its front, so it reads apart from the settings and Windows' Explorer
# -LibraryOnly: only defines the drawing (Draw-Icon, Render) for other scripts (Generate-StoreAssets.ps1 dot-sources it;
#               the palette stays the product's, Indigo-Violet + Emerald).
# -ExplorerOnly: writes the explorer's icon only (CryptDrive-explorer.ico, and the editions' below as -Edition says).
# -Edition All (default) | Full | Trial | Free: which palettes are written. Besides the product's three icons (Full), two
#   palettes for the local test starts of a build that is not the Store's (--local-edition, Test-TrialMode.ps1), the same
#   drawing in other colours, so the three editions read apart at a glance in the taskbar, the notification area and Start:
#     Trial  CryptDrive-trial.ico, -trial-sync.ico, -trial-explorer.ico   the trial (full features): Amber-Gold cloud and
#            folder, a bright Gold-Topaz shield with a deep amber keyhole
#     Free   CryptDrive-free.ico, -free-sync.ico, -free-explorer.ico      the free edition: Slate-Grey cloud and folder, a
#            Rose-Coral shield
#   CryptDrive.csproj embeds those six only when StoreBuild is not true: the Store's package never carries them.
#
# Construction (every number below is on this grid; see specs/CRYPTDRIVE-UI-BEHAVIOR-SPEC.md 13.6):
#   * A 256 x 256 master grid = Windows 11 Fluent's 48 x 48 keyline grid x 5.333. The icons take the same room as the
#     Windows 11 icons they sit beside (measured on Windows 11 from explorer.exe #0 and OneDriveSetup.exe #0, opaque
#     pixels at 256 px): File Explorer's folder spans x 0..255, y 20..243, OneDrive's cloud x 0..255, y 43..208. So the
#     app icon is as wide as OneDrive's (x 2..254: the cloud x 2..228, y 38..194, the shield x 148..254, y 102..234),
#     and the explorer's folder as large as File Explorer's (x 2..254, y 20..242). Side by side in the taskbar, the
#     navigation pane, the notification area and Start, neither looks larger or smaller than Windows' own.
#   * The cloud is one outline of exact circular arcs (no union of loose ellipses and a rounded rectangle): a flat
#     baseline (y 194), a left puff (r 40) and a right puff (r 44) whose bottoms are tangent to that baseline, and a
#     dome (r 72) over them; dome / right puff = 1.64 (the golden ratio, phi = 1.618, on the grid). Each valley
#     between two arcs opens at 88 deg and 94 deg (>= 45 deg), so the contour stays clean down to 16 x 16 px.
#     Layers (Fluent "soft 3D gradient"): the deep royal-indigo dome behind, the vivid indigo-cobalt front body (three
#     tangent puffs on the same baseline), the luminous periwinkle front-left plane, and a soft white rim along the top.
#   * The shield: H / W ~ 1.2 (106 x 132), every corner filleted (crown apex, both shoulders, bottom point) with quadratic
#     curves, two emerald facets (left #34D399 -> #059669, right #10B981 -> #047857) and a faint bevel along its top.
#     The keyhole is ONE path (Geometry.Combine Union of its round head and a gently tapered slot with round ends),
#     its head centred at top + 0.42 H, with room around it so it stays open at 16 and 20 px.
#   * The shield is cut out of the cloud with a thin gap (no outline strokes), so the two read apart at any size.
param([switch]$LibraryOnly, [switch]$ExplorerOnly, [ValidateSet('All', 'Full', 'Trial', 'Free')][string]$Edition = 'All')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$output = Join-Path $PSScriptRoot 'src\CryptDrive\Assets'
[IO.Directory]::CreateDirectory($output) | Out-Null
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)

# ------------------------------------------------------------------ the palettes

# Every colour of the drawing, by edition. Full is the product's (and the Store's) and is what the drawing uses unless
# Use-Palette picks another; the other two are for the local test starts only (see the top).
$script:Palettes = @{
    Full  = @{
        Suffix = ''
        Shadow = '#261E1B4B'; ContactShadow = '#331E1B4B'
        Dome1 = '#6366F1'; Dome2 = '#312E81'; Front1 = '#818CF8'; Front2 = '#4338CA'; Plane1 = '#C7D2FE'; Plane2 = '#6366F1'
        ShieldL1 = '#34D399'; ShieldL2 = '#059669'; ShieldR1 = '#10B981'; ShieldR2 = '#047857'; Key = '#ECFDF5'
        Back1 = '#5B5BD6'; Back2 = '#4338CA'; Plate1 = '#93A5FD'; Plate2 = '#7C83FD'; PlateLine = '#C7D2FE'
        XShieldL1 = '#34D399'; XShieldL2 = '#10B981'; XShieldR1 = '#059669'; XShieldR2 = '#047857'; XKey = '#FFFFFF'
    }
    Trial = @{
        Suffix = '-trial'
        Shadow = '#26451A03'; ContactShadow = '#33451A03'
        Dome1 = '#F59E0B'; Dome2 = '#9A3412'; Front1 = '#FBBF24'; Front2 = '#C2410C'; Plane1 = '#FDE68A'; Plane2 = '#F59E0B'
        ShieldL1 = '#FEF9C3'; ShieldL2 = '#EAB308'; ShieldR1 = '#FACC15'; ShieldR2 = '#CA8A04'; Key = '#713F12'
        Back1 = '#C2410C'; Back2 = '#9A3412'; Plate1 = '#F59E0B'; Plate2 = '#D97706'; PlateLine = '#FCD34D'
        XShieldL1 = '#FEF9C3'; XShieldL2 = '#FACC15'; XShieldR1 = '#EAB308'; XShieldR2 = '#CA8A04'; XKey = '#713F12'
    }
    Free  = @{
        Suffix = '-free'
        Shadow = '#260F172A'; ContactShadow = '#330F172A'
        Dome1 = '#64748B'; Dome2 = '#1E293B'; Front1 = '#94A3B8'; Front2 = '#334155'; Plane1 = '#E2E8F0'; Plane2 = '#64748B'
        ShieldL1 = '#FDA4AF'; ShieldL2 = '#E11D48'; ShieldR1 = '#FB7185'; ShieldR2 = '#BE123C'; Key = '#FFF1F2'
        Back1 = '#475569'; Back2 = '#334155'; Plate1 = '#94A3B8'; Plate2 = '#64748B'; PlateLine = '#CBD5E1'
        XShieldL1 = '#FDA4AF'; XShieldL2 = '#FB7185'; XShieldR1 = '#E11D48'; XShieldR2 = '#BE123C'; XKey = '#FFFFFF'
    }
}
$script:Palette = $script:Palettes.Full

# Draws with the colours of one edition from now on (Full, Trial or Free).
function Use-Palette([string]$name) { $script:Palette = $script:Palettes[$name] }

function Brush([string]$color) {
    $b = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($color))
    $b.Freeze()
    $b
}

function LinearGrad([string]$c1, [string]$c2, [double]$x1 = 0, [double]$y1 = 0, [double]$x2 = 1, [double]$y2 = 1) {
    $g = [Windows.Media.LinearGradientBrush]::new(
        [Windows.Media.ColorConverter]::ConvertFromString($c1),
        [Windows.Media.ColorConverter]::ConvertFromString($c2),
        [Windows.Point]::new($x1, $y1),
        [Windows.Point]::new($x2, $y2))
    $g.Freeze()
    $g
}

function P([double]$x, [double]$y) { [Windows.Point]::new($x, $y) }

# ------------------------------------------------------------------ the grid

# The cloud's construction circles: @(cx, cy, r), each puff tangent to the baseline (OneDrive's band: x 2..228, y 38..194).
$script:Baseline = 194.0
$script:LeftPuff = @(42.0, 154.0, 40.0)     # bottom at 194, left edge at 2
$script:Dome = @(113.0, 110.0, 72.0)        # top at 38; 72 / 44 = 1.64 ~ phi
$script:MiddlePuff = @(113.0, 146.0, 48.0)  # bottom at 194
$script:RightPuff = @(184.0, 150.0, 44.0)   # bottom at 194, right edge at 228

# The upper point where two circles cross (the valley between two puffs of the outline).
function UpperCrossing($a, $b) {
    $dx = $b[0] - $a[0]; $dy = $b[1] - $a[1]
    $d = [Math]::Sqrt($dx * $dx + $dy * $dy)
    $along = ($a[2] * $a[2] - $b[2] * $b[2] + $d * $d) / (2 * $d)
    $h = [Math]::Sqrt([Math]::Max(0, $a[2] * $a[2] - $along * $along))
    $mx = $a[0] + $along * $dx / $d; $my = $a[1] + $along * $dy / $d
    $p1 = P ($mx + $h * $dy / $d) ($my - $h * $dx / $d)
    $p2 = P ($mx - $h * $dy / $d) ($my + $h * $dx / $d)
    if ($p1.Y -le $p2.Y) { $p1 } else { $p2 }
}

# An arc of circle $c drawn clockwise (on the screen) from $from to $to, large or not as the angle it sweeps.
function ArcAlong($ctx, $c, [Windows.Point]$from, [Windows.Point]$to) {
    $a0 = [Math]::Atan2($from.Y - $c[1], $from.X - $c[0])
    $a1 = [Math]::Atan2($to.Y - $c[1], $to.X - $c[0])
    $sweep = $a1 - $a0
    while ($sweep -lt 0) { $sweep += 2 * [Math]::PI }
    $ctx.ArcTo($to, [Windows.Size]::new($c[2], $c[2]), 0, ($sweep -gt [Math]::PI), [Windows.Media.SweepDirection]::Clockwise, $true, $true)
}

# One outline of exact arcs: the circles in order from left to right along the top, the first and the last tangent to
# the baseline, closed by the flat baseline between their bottoms.
function ArcOutline($circles, [double]$dx = 0, [double]$dy = 0) {
    $moved = @($circles | ForEach-Object { , @(($_[0] + $dx), ($_[1] + $dy), $_[2]) })
    $sg = [Windows.Media.StreamGeometry]::new()
    $ctx = $sg.Open()
    $first = $moved[0]; $last = $moved[$moved.Count - 1]
    $start = P $first[0] ($first[1] + $first[2])
    $ctx.BeginFigure($start, $true, $true)
    $from = $start
    for ($i = 0; $i -lt $moved.Count - 1; $i++) {
        $cross = UpperCrossing $moved[$i] $moved[$i + 1]
        ArcAlong $ctx $moved[$i] $from $cross
        $from = $cross
    }
    ArcAlong $ctx $last $from (P $last[0] ($last[1] + $last[2]))
    $ctx.LineTo($start, $true, $true)
    $ctx.Close()
    $sg.Freeze()
    $sg
}

# The whole cloud's silhouette: left puff, dome, right puff, on the baseline.
function CloudFull([double]$dx = 0, [double]$dy = 0) { ArcOutline @($script:LeftPuff, $script:Dome, $script:RightPuff) $dx $dy }

# The front body in front of the dome: three tangent puffs on the same baseline.
function CloudFront { ArcOutline @($script:LeftPuff, $script:MiddlePuff, $script:RightPuff) }

# The luminous front-left plane: the left puff itself (from x 2, no step) and one more puff tangent to the baseline
# (x 54..150), two exact arcs closed by the baseline, kept inside the cloud.
$script:FrontLeftPuff = @(102.0, 146.0, 48.0)  # bottom at 194
function CloudFrontLeft {
    [Windows.Media.Geometry]::Combine((ArcOutline @($script:LeftPuff, $script:FrontLeftPuff)), (CloudFull), 'Intersect', $null)
}

# A soft rim along the top of a shape: the shape less itself moved down by $depth.
function TopRim($geometry, [double]$depth) {
    $moved = $geometry.Clone()
    $moved.Transform = [Windows.Media.TranslateTransform]::new(0, $depth)
    [Windows.Media.Geometry]::Combine($geometry, $moved, 'Exclude', $null)
}

# ------------------------------------------------------------------ the shield and the keyhole

# The heraldic shield (H / W ~ 1.20), every corner filleted: the crown apex, both shoulders and the bottom point.
function ShieldGeometry([double]$cx, [double]$top, [double]$halfW, [double]$h) {
    $w = 2 * $halfW
    $shoulderY = $top + $h * 0.17
    $sideY = $top + $h * 0.50
    $tipY = $top + $h
    $ra = $w * 0.11; $rs = $w * 0.10; $rt = $w * 0.07
    # (the edge from the apex to the right shoulder, as a unit vector)
    $ex = $halfW; $ey = $shoulderY - $top
    $el = [Math]::Sqrt($ex * $ex + $ey * $ey); $ux = $ex / $el; $uy = $ey / $el
    # (the last control of each lower curve, and where its fillet at the tip begins)
    $c2x = $halfW * 0.52; $c2y = $top + $h * 0.93
    $vx = $c2x; $vy = $c2y - $tipY
    $vl = [Math]::Sqrt($vx * $vx + $vy * $vy); $vx = $vx / $vl; $vy = $vy / $vl
    $sg = [Windows.Media.StreamGeometry]::new()
    $ctx = $sg.Open()
    $ctx.BeginFigure((P ($cx + $ux * $ra) ($top + $uy * $ra)), $true, $true)
    $ctx.LineTo((P ($cx + $halfW - $ux * $rs) ($shoulderY - $uy * $rs)), $true, $true)
    $ctx.QuadraticBezierTo((P ($cx + $halfW) $shoulderY), (P ($cx + $halfW) ($shoulderY + $rs)), $true, $true)
    $ctx.LineTo((P ($cx + $halfW) $sideY), $true, $true)
    $ctx.BezierTo((P ($cx + $halfW) ($top + $h * 0.78)), (P ($cx + $c2x) $c2y), (P ($cx + $vx * $rt) ($tipY + $vy * $rt)), $true, $true)
    $ctx.QuadraticBezierTo((P $cx $tipY), (P ($cx - $vx * $rt) ($tipY + $vy * $rt)), $true, $true)
    $ctx.BezierTo((P ($cx - $c2x) $c2y), (P ($cx - $halfW) ($top + $h * 0.78)), (P ($cx - $halfW) $sideY), $true, $true)
    $ctx.LineTo((P ($cx - $halfW) ($shoulderY + $rs)), $true, $true)
    $ctx.QuadraticBezierTo((P ($cx - $halfW) $shoulderY), (P ($cx - $halfW + $ux * $rs) ($shoulderY - $uy * $rs)), $true, $true)
    $ctx.LineTo((P ($cx - $ux * $ra) ($top + $uy * $ra)), $true, $true)
    $ctx.QuadraticBezierTo((P $cx $top), (P ($cx + $ux * $ra) ($top + $uy * $ra)), $true, $true)
    $ctx.Close()
    $sg.Freeze()
    $sg
}

# The keyhole as one path: its round head (centred at top + 0.42 H) and a slot that widens gently downwards, its
# bottom corners rounded; $scale > 1 opens it up for the smallest sizes.
function KeyholeGeometry([double]$cx, [double]$top, [double]$halfW, [double]$h, [double]$scale = 1.0) {
    $w = 2 * $halfW
    $ky = $top + $h * 0.42
    $r = $w * 0.125 * $scale
    $topHalf = $w * 0.045 * $scale
    $bottomHalf = $w * 0.075 * $scale
    $bottom = $ky + $h * 0.27 * [Math]::Min($scale, 1.12)
    $round = $bottomHalf * 0.8
    $head = [Windows.Media.EllipseGeometry]::new((P $cx $ky), $r, $r)
    $sg = [Windows.Media.StreamGeometry]::new()
    $ctx = $sg.Open()
    $ctx.BeginFigure((P ($cx - $topHalf) $ky), $true, $true)
    $ctx.LineTo((P ($cx + $topHalf) $ky), $true, $true)
    $ctx.LineTo((P ($cx + $bottomHalf) ($bottom - $round)), $true, $true)
    $ctx.QuadraticBezierTo((P ($cx + $bottomHalf) $bottom), (P ($cx + $bottomHalf - $round) $bottom), $true, $true)
    $ctx.LineTo((P ($cx - $bottomHalf + $round) $bottom), $true, $true)
    $ctx.QuadraticBezierTo((P ($cx - $bottomHalf) $bottom), (P ($cx - $bottomHalf) ($bottom - $round)), $true, $true)
    $ctx.Close()
    $sg.Freeze()
    [Windows.Media.Geometry]::Combine($head, $sg, 'Union', $null)
}

# The shield with its facets, bevel and keyhole.
function Draw-Shield($dc, [double]$cx, [double]$top, [double]$halfW, [double]$h, [bool]$small, [string]$keyColor,
                     [string]$left1 = '#34D399', [string]$left2 = '#059669', [string]$right1 = '#10B981', [string]$right2 = '#047857') {
    $shield = ShieldGeometry $cx $top $halfW $h
    $dc.DrawGeometry((LinearGrad $left1 $left2 0 0 1 1), $null, $shield)
    $dc.PushClip($shield)
    $dc.DrawRectangle((LinearGrad $right1 $right2 0 0 0.8 1), $null, [Windows.Rect]::new($cx, $top, $halfW + 4, $h + 4))
    if (-not $small) { $dc.DrawGeometry((LinearGrad '#66FFFFFF' '#00FFFFFF' 0 0 0 1), $null, (TopRim $shield 5)) }
    $dc.Pop()
    $dc.DrawGeometry((Brush $keyColor), $null, (KeyholeGeometry $cx $top $halfW $h $(if ($small) { 1.18 } else { 1.0 })))
}

# ------------------------------------------------------------------ the app icon

# Draws the icon $size pixels wide (the 256-unit design, scaled) into the drawing context $dc, at its origin.
function Draw-Icon($dc, [double]$size, [bool]$badge) {
    $small = $size -le 24
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size / 256.0, $size / 256.0))

    # The shield, bottom right: x 148..254, y 102..234 (its right edge at OneDrive's); a little larger at the
    # notification area's sizes (x 142..254, y 98..234), so the keyhole stays open.
    $shalf = if ($small) { 56 } else { 53 }
    $sh = if ($small) { 136 } else { 132 }
    $scx = 254 - $shalf
    $stop = 234 - $sh

    # Ambient drop shadow under the cloud (subtle, skipped at the tray's sizes for crispness)
    if (-not $small) { $dc.DrawGeometry((Brush $script:Palette.Shadow), $null, (CloudFull 0 6)) }
    # Layer 1, the dome behind: deep royal indigo
    $dome = [Windows.Media.EllipseGeometry]::new((P $script:Dome[0] $script:Dome[1]), $script:Dome[2], $script:Dome[2])
    $dc.DrawGeometry((LinearGrad $script:Palette.Dome1 $script:Palette.Dome2 0.2 0 0.8 1), $null, $dome)
    # Layer 2, the front body (three tangent puffs on the baseline): vivid indigo-cobalt
    $dc.DrawGeometry((LinearGrad $script:Palette.Front1 $script:Palette.Front2 0.1 0.1 0.9 1), $null, (CloudFront))
    # Layer 3, the front-left plane: luminous periwinkle
    $dc.DrawGeometry((LinearGrad $script:Palette.Plane1 $script:Palette.Plane2 0 0 0.9 1), $null, (CloudFrontLeft))
    # Layer 4, the top rim: white, 26 % fading to nothing, inside the cloud
    if (-not $small) { $dc.DrawGeometry((LinearGrad '#42FFFFFF' '#00FFFFFF' 0 0 0 1), $null, (TopRim (CloudFull) 6)) }

    # The shield right over the cloud (no cut-out gap), with a soft indigo contact shadow kept inside the cloud.
    if (-not $small) {
        $dc.PushClip((CloudFull))
        $dc.DrawGeometry((Brush $script:Palette.ContactShadow), $null, (ShieldGeometry ($scx - 2) ($stop + 4) ($shalf + 2) $sh))
        $dc.Pop()
    }
    Draw-Shield $dc $scx $stop $shalf $sh $small $script:Palette.Key $script:Palette.ShieldL1 $script:Palette.ShieldL2 $script:Palette.ShieldR1 $script:Palette.ShieldR2

    # Syncing badge (bottom left, sky blue, with the two arrows) while uploading or downloading
    if ($badge) {
        $bx = 62; $by = 190; $br = if ($small) { 52 } else { 42 }
        $dc.DrawEllipse((LinearGrad '#38BDF8' '#0284C7' 0 0 1 1), [Windows.Media.Pen]::new((Brush '#FFFFFF'), $(if ($small) { 12 } else { 8 })), (P $bx $by), $br, $br)
        if ($size -gt 20) {
            $arrow = [Windows.Media.Pen]::new((Brush '#FFFFFF'), $(if ($small) { 14 } else { 10 }))
            $arrow.StartLineCap = 'Round'; $arrow.EndLineCap = 'Round'; $arrow.LineJoin = 'Round'
            $o = 13
            $dc.DrawLine($arrow, (P ($bx - $o) ($by + 18)), (P ($bx - $o) ($by - 16)))
            $dc.DrawLine($arrow, (P ($bx - $o - 9) ($by - 6)), (P ($bx - $o) ($by - 16)))
            $dc.DrawLine($arrow, (P ($bx - $o + 9) ($by - 6)), (P ($bx - $o) ($by - 16)))
            $dc.DrawLine($arrow, (P ($bx + $o) ($by - 18)), (P ($bx + $o) ($by + 16)))
            $dc.DrawLine($arrow, (P ($bx + $o - 9) ($by + 6)), (P ($bx + $o) ($by + 16)))
            $dc.DrawLine($arrow, (P ($bx + $o + 9) ($by + 6)), (P ($bx + $o) ($by + 16)))
        }
    }

    $dc.Pop()
}

function RoundRect([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    [Windows.Media.RectangleGeometry]::new([Windows.Rect]::new($x, $y, $w, $h), $r, $r)
}

# ------------------------------------------------------------------ the explorer's icon

# The explorer's icon, one piece (no badge in a corner, no yellow), as large as Windows 11's File Explorer icon
# (explorer.exe: x 0..255, y 20..243 at 256 px; 16 px: y 1..14): a folder in CryptDrive's indigo (x 2..254, y 20..242:
# a deeper back from y 42 whose tab ends in a smooth S curve, horizontal at both ends, into the back's top; a lighter
# lavender-blue front, y 74..242 with 18 corners, with a crisp light line along its top), and CryptDrive's filleted
# emerald shield with a white keyhole right in the middle of the front (x 73..183, y 92..224; larger at the small
# sizes, so the folder and the shield both read in the taskbar). It reads apart from Windows' yellow File Explorer and
# from the settings' cloud.
function Draw-ExplorerIcon($dc, [double]$size) {
    $small = $size -le 32
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size / 256.0, $size / 256.0))
    $left = 2; $width = 252; $tabTop = 20; $backTop = 42; $bottom = 242; $frontTop = 74; $radius = 18
    # The tab: rounded at its top left, then an S curve (horizontal where it starts and where it meets the back's top).
    $tab = [Windows.Media.StreamGeometry]::new()
    $ctx = $tab.Open()
    $ctx.BeginFigure((P $left ($backTop + 18)), $true, $true)
    $ctx.LineTo((P $left ($tabTop + 14)), $true, $true)
    $ctx.QuadraticBezierTo((P $left $tabTop), (P ($left + 14) $tabTop), $true, $true)
    $ctx.LineTo((P ($left + 92) $tabTop), $true, $true)
    $ctx.BezierTo((P ($left + 107) $tabTop), (P ($left + 111) $backTop), (P ($left + 126) $backTop), $true, $true)
    $ctx.LineTo((P ($left + 126) ($backTop + 18)), $true, $true)
    $ctx.Close()
    $tab.Freeze()
    $back = [Windows.Media.Geometry]::Combine((RoundRect $left $backTop $width ($bottom - $backTop) $radius), $tab, 'Union', $null)
    # (no shadow under the folder: it would reach past File Explorer's bottom edge)
    $dc.DrawGeometry((LinearGrad $script:Palette.Back1 $script:Palette.Back2 0 0 0 1), $null, $back)
    # The front, lower than the back, with a crisp light line along its top.
    $front = RoundRect $left $frontTop $width ($bottom - $frontTop) $radius
    $dc.DrawGeometry((LinearGrad $script:Palette.Plate1 $script:Palette.Plate2 0 0 0 1), $null, $front)
    $dc.PushClip($front)
    $dc.DrawRectangle((Brush $script:Palette.PlateLine), $null, [Windows.Rect]::new($left, $frontTop, $width, $(if ($small) { 9 } else { 6 })))
    $dc.Pop()
    # The shield centred on the front plate (H / W = 1.20: 110 x 132, y 92..224), with a white keyhole.
    $scx = 128
    $shalf = if ($small) { 60 } else { 55 }
    $sh = if ($small) { 144 } else { 132 }
    $stop = ($frontTop + $bottom) / 2.0 - $sh / 2.0
    if (-not $small) { $dc.DrawGeometry((Brush $script:Palette.ContactShadow), $null, (ShieldGeometry $scx ($stop + 5) ($shalf + 1) $sh)) }
    Draw-Shield $dc $scx $stop $shalf $sh $small $script:Palette.XKey $script:Palette.XShieldL1 $script:Palette.XShieldL2 $script:Palette.XShieldR1 $script:Palette.XShieldR2
    $dc.Pop()
}

function Render([int]$size, [bool]$badge, [bool]$explorer = $false) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    if ($explorer) { Draw-ExplorerIcon $dc $size } else { Draw-Icon $dc $size $badge }
    $dc.Close()

    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    , $stream.ToArray()
}

function Write-Icon([string]$path, [bool]$badge, [bool]$explorer = $false) {
    $images = foreach ($size in $sizes) { , (Render $size $badge $explorer) }
    $file = [IO.File]::Create($path)
    $writer = [IO.BinaryWriter]::new($file)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $dimension = $sizes[$i] % 256
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
            $offset += $images[$i].Length
        }
        foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
    }
    finally { $writer.Dispose(); $file.Dispose() }
    foreach ($size in @(16, 24, 32, 48, 256)) {
        [IO.File]::WriteAllBytes((Join-Path $env:TEMP ([IO.Path]::GetFileNameWithoutExtension($path) + "-$size.png")), (Render $size $badge $explorer))
    }
}

if (-not $LibraryOnly) {
    $editions = if ($Edition -eq 'All') { @('Full', 'Trial', 'Free') } else { @($Edition) }
    foreach ($name in $editions) {
        Use-Palette $name
        $suffix = $script:Palette.Suffix
        if (-not $ExplorerOnly) {
            Write-Icon (Join-Path $output "CryptDrive$suffix.ico") $false
            Write-Icon (Join-Path $output "CryptDrive$suffix-sync.ico") $true
        }
        Write-Icon (Join-Path $output "CryptDrive$suffix-explorer.ico") $false $true
    }
    Use-Palette 'Full'
    "Icons ($($editions -join ', ')) written to $output"
}
