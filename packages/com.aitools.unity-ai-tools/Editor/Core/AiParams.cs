using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace UnityAiTools
{
    /// <summary>
    /// 参数读取辅助：统一缺省/类型错误 → invalid_argument。
    /// </summary>
    public static class AiParams
    {
        public static AiResult Err(string message) =>
            AiResult.Fail(AiErrorCodes.InvalidArgument, message);

        public static JObject Obj(JObject p, string key)
        {
            return p?[key] as JObject;
        }

        public static bool TryString(JObject p, string key, out string value)
        {
            value = null;
            if (p == null || p[key] == null || p[key].Type == JTokenType.Null) return false;
            if (p[key].Type == JTokenType.String) { value = (string)p[key]; return true; }
            if (p[key].Type == JTokenType.Integer || p[key].Type == JTokenType.Float)
            {
                value = ((JValue)p[key]).ToString(CultureInfo.InvariantCulture);
                return true;
            }
            throw new System.FormatException($"参数 {key} 需要字符串类型");
        }

        public static bool TryInt(JObject p, string key, out int value)
        {
            value = 0;
            if (p == null || p[key] == null || p[key].Type == JTokenType.Null) return false;
            if (p[key].Type == JTokenType.Integer) { value = (int)p[key]; return true; }
            throw new System.FormatException($"参数 {key} 需要整数类型");
        }

        public static bool TryBool(JObject p, string key, out bool value)
        {
            value = false;
            if (p == null || p[key] == null || p[key].Type == JTokenType.Null) return false;
            if (p[key].Type == JTokenType.Boolean) { value = (bool)p[key]; return true; }
            throw new System.FormatException($"参数 {key} 需要布尔类型");
        }

        public static bool TryFloat(JObject p, string key, out float value)
        {
            value = 0f;
            if (p == null || p[key] == null || p[key].Type == JTokenType.Null) return false;
            if (p[key].Type == JTokenType.Float) { value = (float)p[key]; return true; }
            if (p[key].Type == JTokenType.Integer) { value = (int)p[key]; return true; }
            throw new System.FormatException($"参数 {key} 需要数值类型");
        }

        /// <summary>解析 [x,y,z] 或 {x,y,z} 为 Vector3。</summary>
        public static bool TryVec3(JObject p, string key, out UnityEngine.Vector3 value)
        {
            value = UnityEngine.Vector3.zero;
            var token = p?[key];
            if (token == null || token.Type == JTokenType.Null) return false;

            if (token.Type == JTokenType.Array)
            {
                var arr = (JArray)token;
                if (arr.Count < 3) throw new System.FormatException($"参数 {key} 数组长度至少为 3");
                value = new UnityEngine.Vector3((float)arr[0], (float)arr[1], (float)arr[2]);
                return true;
            }
            if (token.Type == JTokenType.Object)
            {
                var o = (JObject)token;
                value = new UnityEngine.Vector3(
                    (float)(o["x"] ?? 0f), (float)(o["y"] ?? 0f), (float)(o["z"] ?? 0f));
                return true;
            }
            throw new System.FormatException($"参数 {key} 需要数组或对象{{x,y,z}}格式");
        }

        /// <summary>分页参数：page>=1，pageSize 1..200，默认 50。</summary>
        public static (int page, int pageSize) Pagination(JObject p, int defaultPageSize = 50)
        {
            int page = 1, size = defaultPageSize;
            if (TryInt(p, "page", out var pg)) page = pg;
            if (TryInt(p, "pageSize", out var ps)) size = ps;
            if (page < 1) page = 1;
            if (size < 1) size = 1;
            if (size > 200) size = 200;
            return (page, size);
        }

        /// <summary>分页切片。</summary>
        public static (int total, JArray items, bool hasMore) Slice<T>(IEnumerable<T> src, int page, int pageSize, System.Func<T, JToken> conv)
        {
            var list = new List<T>(src);
            int start = (page - 1) * pageSize;
            var arr = new JArray();
            bool more = list.Count > start + pageSize;
            for (int i = start; i < list.Count && i < start + pageSize; i++)
            {
                arr.Add(conv(list[i]));
            }
            return (list.Count, arr, more);
        }
    }
}
