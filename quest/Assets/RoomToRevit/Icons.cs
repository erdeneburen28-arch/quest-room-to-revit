// Menu icons: Google's Material Icons font (Apache 2.0, Assets/Resources/Icons), drawn as text.
// Each button's name (its tooltip) picks its icon here.
using System.Collections.Generic;
using UnityEngine;

namespace RoomToRevit
{
    public static class Icon
    {
        public const char Pin = '\uf10d', Follow = '\ue89f';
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

        /// <summary>Button name -> icon.</summary>
        public static readonly Dictionary<string, char> For = new Dictionary<string, char>
        {
            // Top bar and tabs
            ["Fixed in room"] = Pin,
            ["AI scan"] = '\uf06c',          // smart_toy
            ["Revit model"] = '\ue9fe',      // view_in_ar
            ["3D modeling"] = '\ue9fe',
            ["Object edit (drag corners, edges, faces)"] = '\ue3c2',      // crop_free (corners)
            ["Undo last change (Y)"] = '\ue166',
            ["Point cloud"] = '\ue3ea',      // grain
            ["Measure"] = '\ue41c',          // straighten
            // Build the room
            ["Start over (empty room)"] = '\uf053',   // restart_alt
            ["Tap walls"] = '\ue913',                 // touch_app
            ["Auto from scan, then fix"] = '\ue663',  // auto_fix_high
            ["Fully automatic"] = '\ue65f',           // auto_awesome
            ["Undo"] = '\ue166',
            ["Next step"] = Next,
            ["Door"] = '\ueffd',             // door_front
            ["Window"] = '\uf088',
            ["Stop"] = '\ue047',
            // Point cloud
            ["Scanner gun"] = '\ue1b3',      // gps_fixed
            ["Start scan"] = Play,
            ["Clear scan"] = '\ue16c',       // delete_sweep
            ["Density 1.5 cm"] = '\ue3a5',   // blur_on
            // Measure
            ["Measuring"] = '\ue41c',
            ["Editing"] = '\ue3c9',          // edit
            ["Units: cm"] = '\uea49',        // square_foot
            ["Clear all"] = '\ue16c',
            // Send and layers
            ["Send to Revit"] = '\ue163',    // send
            ["Save on headset"] = '\ue161',  // save
            ["Export files"] = '\ue2c4',     // file_download
            ["Mesh"] = '\ue421',             // texture
            // Edit
            ["Change type"] = '\ue574',      // category
            ["Lower"] = '\ue258',            // vertical_align_bottom
            ["Taller"] = '\ue25a',           // vertical_align_top
            ["Turn 90°"] = '\ue418',         // rotate_90_degrees_ccw
            ["Keep"] = Keep,
            ["Delete"] = '\ue872',
        };
    }
}
