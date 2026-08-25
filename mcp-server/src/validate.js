'use strict';
/**
 * 零依赖迷你 JSON-Schema 校验器：覆盖本工具目录使用的子集。
 *
 * 校验顺序（避免"分支匹配后提前返回跳过同级约束"的漏洞）：
 *   1) enum（任何类型先检查）
 *   2) 类型 + 结构（object/properties/required/additionalProperties/minProperties、
 *      array/items/minItems/maxItems、string/minLength、number/integer/min/max、boolean）
 *   3) 最后 anyOf / oneOf（仅当结构校验通过后作为附加分支检查；
 *      分支匹配成功不短路返回 —— 会落到收尾 return）
 * 校验失败返回字符串错误；通过返回 null。
 */
function validate(schema, value, path = '$') {
  if (schema === undefined || schema === null || schema === true) return null;
  if (typeof schema === 'boolean') return schema ? null : `${path}: 不允许`;

  // ---------- 1) enum（任意类型） ----------
  if (Array.isArray(schema.enum) && !schema.enum.some(v => v === value)) {
    return `${path}: 值必须是 ${JSON.stringify(schema.enum)} 之一（收到 ${JSON.stringify(value)}）`;
  }

  const err = checkStructure(schema, value, path);
  if (err) return err;

  // ---------- 3) anyOf / oneOf（附加分支，成功后继续到收尾） ----------
  if (Array.isArray(schema.anyOf)) {
    for (const sub of schema.anyOf) {
      if (validate(sub, value, path) === null) return null;
    }
    return `${path}: 没有匹配 anyOf 分支`;
  }
  if (Array.isArray(schema.oneOf)) {
    let okCount = 0, lastErr = null;
    for (const sub of schema.oneOf) {
      const e = validate(sub, value, path);
      if (e === null) okCount++; else lastErr = e;
    }
    if (okCount !== 1) {
      return `${path}: oneOf 需要恰好一个分支匹配（匹配 ${okCount} 个；${lastErr || ''}）`;
    }
  }

  return null;
}

function checkStructure(schema, value, path) {
  const wantObject = schema.type === 'object' || schema.properties !== undefined || schema.required !== undefined;

  if (wantObject) {
    if (value === null || typeof value !== 'object' || Array.isArray(value)) {
      return `${path}: 需要对象类型（收到 ${typeOf(value)}）`;
    }
    for (const key of Object.keys(schema.properties || {})) {
      const sub = schema.properties[key];
      if (sub === undefined || sub === null) continue;
      if (value[key] === undefined) {
        if (sub.required === true) return `${path}.${key}: 缺少必填字段`;
        continue;
      }
      // 显式提供的值必须完整校验（类型/范围/枚举/子结构）
      const e = validate(sub, value[key], `${path}.${key}`);
      if (e) return e;
    }
    for (const key of (schema.required || [])) {
      if (value[key] === undefined) return `${path}.${key}: 缺少必填字段`;
      const sub = schema.properties && schema.properties[key];
      if (sub) {
        const e = validate(sub, value[key], `${path}.${key}`);
        if (e) return e;
      }
    }
    if (schema.additionalProperties === false) {
      for (const key of Object.keys(value)) {
        if (!(schema.properties && schema.properties[key])) {
          return `${path}.${key}: 存在未声明的字段（additionalProperties=false）`;
        }
      }
    }
    if (schema.minProperties !== undefined && Object.keys(value).length < schema.minProperties) {
      return `${path}: 字段数少于 ${schema.minProperties}`;
    }
    return null;
  }

  if (schema.type === 'array') {
    if (!Array.isArray(value)) return `${path}: 需要数组类型（收到 ${typeOf(value)}）`;
    if (schema.minItems !== undefined && value.length < schema.minItems) return `${path}: 至少 ${schema.minItems} 项`;
    if (schema.maxItems !== undefined && value.length > schema.maxItems) return `${path}: 至多 ${schema.maxItems} 项`;
    if (schema.items) {
      for (let i = 0; i < value.length; i++) {
        const e = validate(schema.items, value[i], `${path}[${i}]`);
        if (e) return e;
      }
    }
    return null;
  }

  if (schema.type === 'string') {
    if (typeof value !== 'string') return `${path}: 需要字符串（收到 ${typeOf(value)}）`;
    if (schema.minLength !== undefined && value.length < schema.minLength) return `${path}: 长度至少 ${schema.minLength}`;
    return null;
  }

  if (schema.type === 'number' || schema.type === 'integer') {
    if (typeof value !== 'number' || Number.isNaN(value)) return `${path}: 需要数字（收到 ${typeOf(value)}）`;
    if (schema.type === 'integer' && !Number.isInteger(value)) return `${path}: 需要整数`;
    if (schema.minimum !== undefined && value < schema.minimum) return `${path}: 需要 ≥ ${schema.minimum}`;
    if (schema.maximum !== undefined && value > schema.maximum) return `${path}: 需要 ≤ ${schema.maximum}`;
    return null;
  }

  if (schema.type === 'boolean') {
    if (typeof value !== 'boolean') return `${path}: 需要布尔（收到 ${typeOf(value)}）`;
    return null;
  }

  return null; // 无约束（如 value 泛化字段）
}

function typeOf(v) {
  if (v === null) return 'null';
  if (Array.isArray(v)) return 'array';
  return typeof v;
}

module.exports = { validate };
