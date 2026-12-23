using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace KingdomHeartsPlugin.UIElements.Command
{
    /// <summary>
    /// Where the middle of a target's body really is right now, read from its posed skeleton: right for tall and small targets, ones that
    /// float, and ones that sit or lie down. Only reads; nothing in the game is changed.
    /// </summary>
    public static unsafe class TargetCentre
    {
        /// <summary>False for things without a skeleton, such as aetherytes and doors.</summary>
        public static bool Find(IGameObject target, out Vector3 centre)
        {
            centre = default;
            var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
            if (go == null || go->DrawObject == null || go->DrawObject->GetObjectType() != ObjectType.CharacterBase) return false;
            var skeleton = ((CharacterBase*)go->DrawObject)->Skeleton;
            if (skeleton == null || skeleton->PartialSkeletonCount == 0 || skeleton->PartialSkeletons == null) return false;
            var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);   // 0 is the body; hair, face and gear come after it
            if (pose == null || pose->Skeleton == null || pose->ModelPose.Data == null || pose->Skeleton->Bones.Data == null) return false;

            var count = Math.Min(pose->ModelPose.Length, pose->Skeleton->Bones.Length);
            if (count is <= 0 or > 2000) return false;
            Vector3 torso = default, low = new(float.MaxValue), high = new(float.MinValue);
            int found = 0, seen = 0;
            for (var i = 0; i < count; i++)
            {
                var b = pose->ModelPose.Data[i].Translation; var at = new Vector3(b.X, b.Y, b.Z);
                if (!float.IsFinite(at.X + at.Y + at.Z)) continue;
                var name = Name(pose->Skeleton->Bones.Data[i].Name.StringAndFlag);
                if (IsTorso(name)) { torso += at; found++; }
                if (i == 0 || name.StartsWith("n_"u8)) continue;   // the root and helper points aren't part of the body
                low = Vector3.Min(low, at); high = Vector3.Max(high, at); seen++;
            }
            // from the hips to the chest; for a body with no such bones, the middle of all of them
            if (found > 0) centre = torso / found; else if (seen > 0) centre = (low + high) / 2; else return false;

            var place = skeleton->Transform;
            Vector3 scale = place.Scale, position = place.Position; Quaternion turn = place.Rotation;
            centre = position + Vector3.Transform(centre * scale, turn);
            return float.IsFinite(centre.X + centre.Y + centre.Z) && Vector3.Distance(centre, target.Position) < 100f;
        }

        private static bool IsTorso(ReadOnlySpan<byte> n) =>
            n.SequenceEqual("j_kosi"u8) || n.SequenceEqual("j_sebo_a"u8) || n.SequenceEqual("j_sebo_b"u8) || n.SequenceEqual("j_sebo_c"u8);

        private static ReadOnlySpan<byte> Name(byte* flagged)
        {
            var p = (byte*)((ulong)flagged & ~1UL);   // Havok keeps a flag in the lowest bit
            if (p == null) return default;
            var n = 0; while (n < 64 && p[n] != 0) n++;
            return new ReadOnlySpan<byte>(p, n);
        }
    }
}
