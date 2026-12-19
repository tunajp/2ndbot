#!/usr/bin/env bash
# 立川君の状態ファイル（会話記憶・friends.json・patrol.json・ログ）を
# GCP VMから運用者側へ取得して世代管理する。
# .settings.xml（認証情報）はホワイトリスト方式で含めない。
#
# 使い方:
#   BACKUP_DIR=~/tachikawa-backups bash scripts/backup-from-vm.sh
# 環境変数:
#   VM_NAME   (既定 tachikawavm)
#   VM_ZONE   (既定 us-west1-b)
#   APP_DIR   (既定 /opt/2ndbot)
#   BACKUP_DIR(既定 ~/tachikawa-backups)
#   KEEP      (既定 14 世代)
set -euo pipefail

VM_NAME="${VM_NAME:-tachikawavm}"
VM_ZONE="${VM_ZONE:-us-west1-b}"
APP_DIR="${APP_DIR:-/opt/2ndbot}"
BACKUP_DIR="${BACKUP_DIR:-$HOME/tachikawa-backups}"
KEEP="${KEEP:-14}"

# ホワイトリスト: これ以外は取得しない（.settings.xml を含めないため）
TARGETS="bots memory friends.json patrol.json log"

mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"

stamp="$(TZ=Asia/Tokyo date +%Y%m%d-%H%M%S)"
remote_tmp="/tmp/tachikawa-backup-${stamp}.tar.gz"
local_file="$BACKUP_DIR/tachikawa-backup-${stamp}.tar.gz"

cleanup_remote() {
  gcloud compute ssh "$VM_NAME" --zone="$VM_ZONE" --tunnel-through-iap \
    --command="sudo rm -f '$remote_tmp'" >/dev/null 2>&1 || true
}
trap cleanup_remote EXIT

# VM上でtar作成（存在する対象だけ）し、sha256を出す
remote_sha="$(
  gcloud compute ssh "$VM_NAME" --zone="$VM_ZONE" --tunnel-through-iap --command="
    sudo bash -c '
      set -e
      cd $APP_DIR
      targets=\"\"
      for t in $TARGETS; do [ -e \$t ] && targets=\"\$targets \$t\"; done
      [ -n \"\$targets\" ] || { echo no-targets >&2; exit 1; }
      tar czf $remote_tmp \$targets
      sha256sum $remote_tmp | cut -d\" \" -f1
    '
  " 2>/dev/null | tail -n 1
)"
[ -n "$remote_sha" ] || { echo "backup: remote tar failed" >&2; exit 1; }

gcloud compute scp "$VM_NAME:$remote_tmp" "$local_file" \
  --zone="$VM_ZONE" --tunnel-through-iap >/dev/null
chmod 600 "$local_file"

local_sha="$(sha256sum "$local_file" | cut -d' ' -f1)"
if [ "$local_sha" != "$remote_sha" ]; then
  echo "backup: sha256 mismatch (remote=$remote_sha local=$local_sha)" >&2
  rm -f "$local_file"
  exit 1
fi

# 認証情報ファイルが混入していないか最終確認
if tar tzf "$local_file" | grep -q 'settings\.xml'; then
  echo "backup: .settings.xml found in archive, deleting" >&2
  rm -f "$local_file"
  exit 1
fi

# 世代管理: 新しい順に KEEP 世代だけ残す
ls -1t "$BACKUP_DIR"/tachikawa-backup-*.tar.gz 2>/dev/null \
  | tail -n "+$((KEEP + 1))" | while read -r old; do rm -f "$old"; done

echo "backup ok: $local_file"
