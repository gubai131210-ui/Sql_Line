"""读取 Sql_Line 配置，仅查询测量记录。SN 在 SQL 内分组，不传回 Python。"""
import re
import xml.etree.ElementTree as ET
from pathlib import Path

import pandas as pd
import pyodbc

HERE = Path(__file__).resolve().parent
CONFIG = HERE.parent / "Sql_Line" / "App.config"
FIELDS = ["time", "factory", "cc", "mx", "pos", "ratio", "value", "torque"]
POINTS = [f"p{i}" for i in range(1, 13)]
_PAIR = re.compile(r"""\s*([^;=]+?)\s*=\s*(?:"((?:[^"]|"")*)"|'((?:[^']|'')*)'|([^;]*))\s*(?:;|$)""")


def parse_config(path):
    node = ET.parse(path).find("./connectionStrings/add[@name='MeasureDB']")
    if node is None:
        raise ValueError("未找到 MeasureDB")
    values = {}
    raw = node.attrib["connectionString"].strip()
    while raw:
        match = _PAIR.match(raw)
        if not match:
            raise ValueError("MeasureDB 连接字符串格式不支持")
        key, double, single, plain = match.groups()
        if double is not None:
            value = double.replace('""', '"')
        elif single is not None:
            value = single.replace("''", "'")
        else:
            value = plain.strip()
        values[key.lower().strip()] = value
        raw = raw[match.end():].lstrip(" ;")
    for alias, name in (("server", "data source"), ("database", "initial catalog"),
                        ("uid", "user id"), ("pwd", "password")):
        if alias in values:
            values.setdefault(name, values[alias])
    return values


def odbc_string(values, driver):
    def quote(value):
        return "{" + value.replace("}", "}}") + "}"

    fields = {"DRIVER": driver, "SERVER": values["data source"],
              "DATABASE": values["initial catalog"]}
    if values.get("integrated security", "").lower() in {"true", "yes", "sspi"}:
        fields["Trusted_Connection"] = "Yes"
    else:
        fields.update(UID=values["user id"], PWD=values["password"])
    for option in ("encrypt", "trustservercertificate"):
        enabled = values.get(option, "false").lower() in {"true", "yes", "1"}
        fields[option] = "yes" if enabled else "no"
    return ";".join(f"{k}={quote(v) if k in {'DRIVER','SERVER','DATABASE','UID','PWD'} else v}"
                    for k, v in fields.items()) + (
        ";ApplicationIntent=ReadOnly;APP=SqlLineFirstPush")


def measurement_query(*, full_trace=False):
    # 全历史排名后再选时间窗，避免把跨日复测当作新产品初测。
    pivot = ",\n".join(
        f"MAX(CASE WHEN PointIndex={i} THEN CAST(PointValue*100 AS int) END) AS p{i}"
        for i in range(1, 13)
    )
    first_pair = "" if full_trace else "WHERE a.row_num<=2"
    return f"""
    WITH ordered AS (
      SELECT Id, MIN(Id) OVER (PARTITION BY SN) AS anon,
        ROW_NUMBER() OVER (PARTITION BY SN ORDER BY CollectTime,Id) AS row_num,
        CollectTime AS [time], SUBSTRING(SN,4,2) AS factory, CorrectionCount cc,
        CAST(MaxEccentricVal*100 AS int) mx, MaxEccentricPos pos,
        CAST(CorrectionRatio*100 AS int) ratio, CorrectionValue AS [value], Torque
      FROM dbo.ShapingRecord WHERE Id<=? AND SUBSTRING(SN,4,2) IN ('38','46')
    ), points AS (
      SELECT RecordId, {pivot} FROM dbo.ShapingPoint
      WHERE RecordId<=? GROUP BY RecordId
    )
    SELECT a.anon,a.row_num,a.[time],a.factory,a.cc,a.mx,a.pos,a.ratio,a.[value],
      a.Torque AS torque,{','.join('p.'+p for p in POINTS)}
    FROM ordered a LEFT JOIN points p ON a.Id=p.RecordId
    {first_pair} ORDER BY a.[time],a.Id OPTION(MAXDOP 1)
    """


def load_records(limit=None, config=CONFIG, *, full_trace=False):
    drivers = [f"ODBC Driver {i} for SQL Server" for i in (18, 17)]
    driver = next((d for d in drivers if d in pyodbc.drivers()), None)
    if driver is None:
        raise RuntimeError("需安装 Microsoft ODBC Driver 18 或 17")
    conn = None
    try:
        conn = pyodbc.connect(odbc_string(parse_config(config), driver),
                              timeout=8, autocommit=True, readonly=True)
        conn.timeout = 90
        cur = conn.cursor()
        cur.execute("SET LOCK_TIMEOUT 3000; SET DEADLOCK_PRIORITY LOW; SET NOCOUNT ON")
        high = int(cur.execute("SELECT MAX(Id) FROM dbo.ShapingRecord").fetchval())
        if limit is not None and not 0 < limit <= high:
            raise ValueError("无效的快照上限")
        high = limit or high
        cur.execute(measurement_query(full_trace=full_trace), high, high)
        names = [c[0] for c in cur.description]
        rows = pd.DataFrame.from_records(cur.fetchall(), columns=names)
        return high, rows
    except pyodbc.Error as exc:
        raise RuntimeError(f"SQL Server 只读查询失败，SQLSTATE={exc.args[0][:5]}") from None
    finally:
        if conn is not None:
            conn.close()
