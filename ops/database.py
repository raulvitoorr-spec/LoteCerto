"""Make a checked SQL Server backup or restore it into a new database."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess
from tempfile import TemporaryDirectory
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
DB_NAME = re.compile(r"[A-Za-z][A-Za-z0-9_]{0,63}\Z")
SQLCMD = 'exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -I -l 10 -b -W -h -1 -s "|" "$@"'


def docker(*args, capture=False, check=True, timeout=180):
    return subprocess.run(["docker", "compose", *args], cwd=ROOT, check=check,
                          capture_output=capture, text=capture, encoding="utf-8" if capture else None,
                          timeout=timeout)


def sql(statement, database="master"):
    response = docker("exec", "-T", "sql", "sh", "-c", SQLCMD, "sqlcmd", "-d", database,
                      "-Q", "SET NOCOUNT ON; " + statement, capture=True, check=False)
    if response.returncode:
        raise RuntimeError((response.stdout + response.stderr).strip())
    return response.stdout.strip()


def literal(value):
    return "N'" + value.replace("'", "''") + "'"


def identifier(name):
    if not DB_NAME.fullmatch(name):
        raise ValueError("Use de 1 a 64 caracteres ASCII no nome, começando por uma letra.")
    return "[" + name + "]"


def remove_staged(path):
    docker("exec", "-T", "sql", "rm", "-f", "--", path, capture=True, check=False)


def backup(database, target):
    name = identifier(database)
    if target.exists():
        raise FileExistsError(target)
    target.parent.mkdir(parents=True, exist_ok=True)
    staged = "/var/opt/mssql/data/lotecerto_" + uuid4().hex + ".bak"
    try:
        sql(f"BACKUP DATABASE {name} TO DISK = {literal(staged)} WITH COPY_ONLY, CHECKSUM, INIT;")
        sql(f"RESTORE VERIFYONLY FROM DISK = {literal(staged)} WITH CHECKSUM;")
        with TemporaryDirectory(dir=target.parent) as temporary:
            downloaded = Path(temporary) / "export.bak"
            docker("cp", f"sql:{staged}", str(downloaded))
            with downloaded.open("rb") as source, target.open("xb") as destination:
                shutil.copyfileobj(source, destination)
    finally:
        remove_staged(staged)


def restore(source, keep):
    if not source.is_file() or source.stat().st_size == 0:
        raise ValueError("Informe um arquivo .bak existente e não vazio.")
    suffix = uuid4().hex[:12]
    database = "LoteCertoRecovery_" + suffix
    name = identifier(database)
    staged = "/var/opt/mssql/data/lotecerto_restore_" + suffix + ".bak"
    attempted = False
    verified = False
    try:
        docker("cp", str(source), f"sql:{staged}")
        filelist = sql(f"RESTORE FILELISTONLY FROM DISK = {literal(staged)};")
        files = [line.split("|", 3) for line in filelist.splitlines()]
        files = [(parts[0], parts[2]) for parts in files if len(parts) == 4 and parts[2] in {"D", "L"}]
        if sorted(kind for _, kind in files) != ["D", "L"]:
            raise RuntimeError("O backup deve conter um arquivo de dados e um de log.")
        sql(f"IF DB_ID({literal(database)}) IS NOT NULL THROW 50001, 'Database already exists', 1;")
        moves = ", ".join(f"MOVE {literal(logical)} TO {literal('/var/opt/mssql/data/' + database + ('.mdf' if kind == 'D' else '.ldf'))}"
                          for logical, kind in files)
        attempted = True
        sql(f"RESTORE DATABASE {name} FROM DISK = {literal(staged)} WITH {moves}, CHECKSUM, RECOVERY;")
        sql(f"DBCC CHECKDB ({name}) WITH NO_INFOMSGS, ALL_ERRORMSGS;")
        result = snapshot(database)
        verified = True
        return {"database": database, "kept": keep, "snapshot": result}
    finally:
        try:
            if attempted and not (keep and verified):
                sql(f"IF DB_ID({literal(database)}) IS NOT NULL BEGIN "
                    f"ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {name}; END;")
        finally:
            remove_staged(staged)


def snapshot(database="LoteCerto"):
    identifier(database)
    row = sql("SELECT (SELECT COUNT_BIG(*) FROM dbo.Lots), "
              "(SELECT COALESCE(SUM(CONVERT(bigint, AvailableBoxes)), 0) FROM dbo.Lots), "
              "(SELECT COUNT_BIG(*) FROM dbo.Reservations), "
              "(SELECT COUNT_BIG(*) FROM dbo.Receipts), "
              "(SELECT COUNT_BIG(*) FROM dbo.PickingTasks);", database).split("|")
    keys = ("lots", "availableBoxes", "reservations", "receipts", "pickingTasks")
    return dict(zip(keys, map(int, row), strict=True))


def requeue(database, apply=False):
    identifier(database)
    candidates = """FROM dbo.Outbox AS event
        JOIN dbo.Reservations AS reservation ON reservation.Id = event.Id
        WHERE event.PublishedAt IS NOT NULL AND reservation.CollectedAt IS NULL
          AND reservation.CancelledAt IS NULL
          AND NOT EXISTS (SELECT 1 FROM dbo.PickingTasks AS task WHERE task.Id = reservation.Id)"""
    if apply:
        count = sql("UPDATE event SET PublishedAt = NULL " + candidates + "; SELECT @@ROWCOUNT;", database)
    else:
        count = sql("SELECT COUNT_BIG(*) " + candidates + ";", database)
    return int(count)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for command in ("backup", "verify", "restore-new"):
        item = commands.add_parser(command)
        item.add_argument("file", type=Path)
        if command == "backup":
            item.add_argument("--database", default="LoteCerto")
    replay = commands.add_parser("requeue", help="List the eligible events, or mark them for replay.")
    replay.add_argument("--database", default="LoteCerto")
    replay.add_argument("--apply", action="store_true")
    args = parser.parse_args()
    if args.command == "requeue":
        print(json.dumps({"database": args.database, "applied": args.apply,
                          "eligibleEvents": requeue(args.database, args.apply)}))
        return
    path = args.file.resolve()
    if args.command == "backup":
        backup(args.database, path)
        print(json.dumps({"backup": str(path), "bytes": path.stat().st_size}))
    else:
        print(json.dumps(restore(path, keep=args.command == "restore-new")))


if __name__ == "__main__":
    main()

