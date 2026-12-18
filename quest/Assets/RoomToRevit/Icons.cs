// Menu icons: Google's Material Icons font (Apache 2.0, Assets/Resources/Icons), drawn as text.
// Each button's name (its tooltip) picks its icon here.
using System.Collections.Generic;
using UnityEngine;

namespace RoomToRevit
{
    public static class Icon
    {
        public const char Pin = '\uf10d', Follow = '\ue536', Handheld = '\ue925', Resize = '\uf1ce';
        public const char Select = '\ue569', EditShape = '\ue3c2', Ruler = '\ue41c', Edit = '\ue3c9', Camera = '\ue412';
        public const char Eye = '\ue8f4', EyeOff = '\ue8f5', RayGun = '\ue1b3', Grain = '\ue3ea';
        public const char Play = '\ue037', Pause = '\ue034', Spray = '\ue3a5', Erase = '\ueb77';
        public const char Keep = '\ue5ca', KeepAll = '\ue877';
        public const char Next = '\ue5c8', Finish = '\uf06e';

        private static Font _font;
        private static bool _tried;

        public static Font Font
        {
            get
            {
                if (!_tried) { _tried = true; _font = Resources.Load<Font>("Icons/MaterialIcons-Regular"); }
                return _font;
            }
        }

        /// <summary>Buttons with two icons side by side.</summary>
        public static readonly Dictionary<string, string> Pair = new Dictionary<string, string>
        {
            ["Point cloud spray meshing"] = "\ue3ea\ue1b3",   // grain + ray gun
            ["AI scan + add dots"] = "\uf06c\ue3ea",          // smart_toy + grain
            ["Add dots + auto scan"] = "\uf04e\ue3ea",        // radar + grain
        };

        /// <summary>Button name -> icon.</summary>
        public static readonly Dictionary<string, char> For = new Dictionary<string, char>
        {
            // Corners and top bar
            ["Fixed in room"] = Pin,
            ["Resize"] = Resize,
            ["Files"] = '\ue2c8',           // folder_open
            ["Close"] = '\ue5cd',
            // Modes
            ["Point cloud"] = Grain,
            ["Mesh"] = '\ue421',            // texture
            ["3D modeling"] = '\ue9fe',     // view_in_ar
            ["Measure"] = Ruler,
            ["Show / hide"] = Eye,
            // Point cloud
            ["Auto scan"] = '\uf04e',       // radar
            ["Ray gun"] = RayGun,
            ["Delete all points"] = '\ue92b', // delete_forever
            ["Density 1.5 cm"] = '\ue3a5',  // blur_on
            // Mesh
            ["Spray mesh"] = RayGun,
            ["Generate from all points"] = '\ue3ec', // grid_on
            ["Clear all mesh"] = '\ue92b',
            // 3D modeling
            ["Walls from point cloud"] = '\ue663',  // auto_fix_high
            ["Tap walls"] = '\ue913',               // touch_app
            ["AI furniture scan"] = '\uf06c',       // smart_toy
            ["Edit"] = Edit,
            ["AI scan"] = '\uf06c',                 // smart_toy
            ["Scanning"] = '\uf04e',                // radar
            ["Keep all guesses"] = KeepAll,
            ["Delete all guesses"] = '\ue16c',      // delete_sweep
            ["Start over (empty room)"] = '\uf053', // restart_alt
            ["Select"] = Select,
            ["Edit shape"] = EditShape,
            ["Undo last change (Y)"] = '\ue166',
            ["Keep"] = Keep,
            ["Change type"] = '\ue574',     // category
            ["Copy"] = '\ue14d',            // content_copy
            ["Delete"] = '\ue872',
            ["Undo"] = '\ue166',
            ["Next step"] = Next,
            ["Door"] = '\ueffd',            // door_front
            ["Window"] = '\uf088',
            ["Stop"] = '\ue047',
            // Measure
            ["Length"] = Ruler,
            ["Area"] = '\ue25e',            // format_shapes
            ["Volume"] = '\ue84d',          // 3d_rotation
            ["Measuring"] = Ruler,
            ["Editing"] = Edit,
            ["Units: cm"] = '\uea49',       // square_foot
            ["Clear all"] = '\ue16c',       // delete_sweep
            // Files
            ["Send to Revit"] = '\ue163',   // send
            ["Link to Revit"] = '\ue157',   // link
            ["Export as Revit"] = '\ue2c4', // file_download
            ["Open files"] = '\ue2c7',      // folder
            ["Voice typing"] = '\ue029',    // mic
            ["Draw box"] = '\ue146',        // add_box
            // 3D modeling tabs (Manual | Auto | Edit)
            ["Manual"] = '\ue913',          // touch_app
            ["Auto"] = '\ue663',            // auto_fix_high
            ["Quick (1 tap)"] = '\ue913',
            ["Corners (3-4)"] = '\ue837',   // radio_button_checked
            ["Next"] = Next,
            ["Start over"] = '\uf053',      // restart_alt
            ["Auto scan (dots I have)"] = '\uf04e', // radar
            ["Keep all"] = KeepAll,
            ["Move"] = '\ue89f',            // open_with
            ["Push / pull"] = '\ue5d7',     // unfold_more
            ["Move edge"] = '\ue922',       // timeline
            ["Move corner"] = '\ue837',
            ["Redo"] = '\ue15a',
            ["Quit app"] = '\ue8ac',        // power_settings_new
            ["Save on headset"] = '\ue161', // save
            ["Export files"] = '\ue2c4',    // file_download
            ["Import last saved"] = '\ue2c6', // file_upload
        };
    }
}
