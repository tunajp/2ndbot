#!/usr/bin/env bash
# publishしたtar.gzをGCP VMへデプロイする。手作業の入れ替えで
# BOTフォルダ (bots/) を引き継ぎ忘れる事故 (2026-12-23/25) の再発防止として、
# 以下を必須手順として固定する:
#   1. デプロイ前に bots/ のファイル一覧・サイズ・記憶件数を記録する
#   2. bots/ が空なら (初回デプロイでない限り) 中止する
#   3. bots/ のデータだけのスナップショットをVM上に残す
#   4. .settings.xml と bots/ 丸ごとを引き継ぐ (個別ファイルのリストに頼らない)
#   5. 起動前にファイル一覧・記憶件数がデプロイ前と一致するか確認し、
#      一致しなければ起動せず旧版へロールバックする
#   6. 起動後に Login success と (patrol.json があった場合は)
#      patrol: config loaded をジャーナルで確認する
#
# 使い方:
#   bash scripts/deploy-to-vm.sh <publish.tar.gz>
# 環境変数:
#   VM_NAME (既定 tachikawavm) / VM_ZONE (既定 us-west1-b)
#   APP_DIR (既定 /opt/2ndbot) / SERVICE (既定 2ndbot) / APP_OWNER (既定 tachikawa)
#   ALLOW_EMPTY_BOTS=1  初回デプロイ等、bots/ が無くてよい場合のみ
#   DEPLOY_DRY_RUN=1    転送・入れ替えをせず手順だけ表示する
set -euo pipefail

TARBALL="${1:-}"
VM_NAME="${VM_NAME:-tachikawavm}"
VM_ZONE="${VM_ZONE:-us-west1-b}"
APP_DIR="${APP_DIR:-/opt/2ndbot}"
SERVICE="${SERVICE:-2ndbot}"
APP_OWNER="${APP_OWNER:-tachikawa}"
ALLOW_EMPTY_BOTS="${ALLOW_EMPTY_BOTS:-0}"

[ -n "$TARBALL" ] && [ -f "$TARBALL" ] || {
  echo "usage: bash scripts/deploy-to-vm.sh <publish.tar.gz>" >&2; exit 2; }

# tarballに認証情報やBOTデータが混ざっていないか確認する
# (混ざっていると引き継ぎを上書きしてしまう)
if tar tzf "$TARBALL" | grep -Eq '(^|/)\.settings\.xml$|(^|/)bots/'; then
  echo "deploy: tarball contains .settings.xml or bots/, refusing" >&2
  exit 1
fi

stamp="$(TZ=Asia/Tokyo date +%Y%m%d-%H%M%S)"
remote_tar="/tmp/2ndbot-deploy-${stamp}.tar.gz"

if [ "${DEPLOY_DRY_RUN:-0}" = "1" ]; then
  echo "dry-run: scp $TARBALL -> $VM_NAME:$remote_tar"
  echo "dry-run: remote swap $APP_DIR (preserve .settings.xml + bots/ whole, verify manifest, rollback on mismatch)"
  echo "dry-run: start $SERVICE and check Login success / patrol: config loaded"
  exit 0
fi

gcloud compute scp "$TARBALL" "$VM_NAME:$remote_tar" \
  --zone="$VM_ZONE" --tunnel-through-iap >/dev/null
echo "deploy: uploaded $remote_tar"

# リモート側の入れ替え。引数は環境変数として渡す
gcloud compute ssh "$VM_NAME" --zone="$VM_ZONE" --tunnel-through-iap \
  --command="sudo env APP_DIR='$APP_DIR' SERVICE='$SERVICE' APP_OWNER='$APP_OWNER' ALLOW_EMPTY_BOTS='$ALLOW_EMPTY_BOTS' REMOTE_TAR='$remote_tar' STAMP='$stamp' SNAP_DIR='${SNAP_DIR:-/opt/2ndbot-data-backups}' bash -s" <<'REMOTE'
set -euo pipefail

manifest() {
  # $1 = アプリフォルダ。bots/ のファイル一覧+サイズと記憶件数だけを出す
  # (中身やUUIDは出さない: memory配下は件数に畳む)
  (
    cd "$1"
    [ -f .settings.xml ] && echo "settings present" || echo "settings absent"
    if [ -d bots ]; then
      find bots -type f ! -path '*/memory/*' -printf '%p %s\n' | sort
      echo "memory-files $(find bots -path '*/memory/*' -type f | wc -l)"
      echo "memory-bytes $(find bots -path '*/memory/*' -type f -printf '%s\n' | awk '{s+=$1} END {print s+0}')"
    else
      echo "bots absent"
    fi
  )
}

OLD_DIR="${APP_DIR}.old"
FAILED_DIR="${APP_DIR}.failed-${STAMP}"
SNAP_DIR="${SNAP_DIR:-/opt/2ndbot-data-backups}"
before="$(mktemp)"
after="$(mktemp)"
trap 'rm -f "$before" "$after" "$REMOTE_TAR"' EXIT

[ -d "$APP_DIR" ] || { echo "deploy: $APP_DIR not found" >&2; exit 1; }

echo "deploy: stopping $SERVICE"
systemctl stop "$SERVICE" || true

manifest "$APP_DIR" > "$before"
echo "deploy: manifest before:"
cat "$before"

if grep -q '^bots absent$' "$before" && [ "$ALLOW_EMPTY_BOTS" != "1" ]; then
  echo "deploy: bots/ is missing in current install; refusing to deploy" >&2
  echo "deploy: (set ALLOW_EMPTY_BOTS=1 only for a genuine first deploy)" >&2
  systemctl start "$SERVICE" || true
  exit 1
fi
if ! grep -q '^settings present$' "$before"; then
  echo "deploy: .settings.xml is missing in current install; refusing to deploy" >&2
  systemctl start "$SERVICE" || true
  exit 1
fi

# bots/ データだけのスナップショットを残す (.old が次回上書きされても復旧できるように)
if [ -d "$APP_DIR/bots" ]; then
  mkdir -p "$SNAP_DIR"
  chmod 700 "$SNAP_DIR"
  tar czf "$SNAP_DIR/bots-${STAMP}.tar.gz" -C "$APP_DIR" bots
  chmod 600 "$SNAP_DIR/bots-${STAMP}.tar.gz"
  echo "deploy: data snapshot $SNAP_DIR/bots-${STAMP}.tar.gz"
fi

# 旧版を退避して新版を展開する
rm -rf "$OLD_DIR"
mv "$APP_DIR" "$OLD_DIR"
mkdir -p "$APP_DIR"
tar xzf "$REMOTE_TAR" -C "$APP_DIR"

# 引き継ぎ: .settings.xml と bots/ 丸ごと。旧配置のデータもあれば残す
cp -a "$OLD_DIR/.settings.xml" "$APP_DIR/.settings.xml"
if [ -d "$OLD_DIR/bots" ]; then
  cp -a "$OLD_DIR/bots" "$APP_DIR/bots"
fi
for legacy in log memory friends.json patrol.json scripts; do
  if [ -e "$OLD_DIR/$legacy" ] && [ ! -e "$APP_DIR/$legacy" ]; then
    cp -a "$OLD_DIR/$legacy" "$APP_DIR/$legacy"
  fi
done
chown -R "$APP_OWNER" "$APP_DIR"
chmod 750 "$APP_DIR"
chmod 600 "$APP_DIR/.settings.xml"

manifest "$APP_DIR" > "$after"
echo "deploy: manifest after:"
cat "$after"

if ! diff -u "$before" "$after"; then
  echo "deploy: manifest mismatch, rolling back without starting new version" >&2
  mv "$APP_DIR" "$FAILED_DIR"
  mv "$OLD_DIR" "$APP_DIR"
  systemctl start "$SERVICE" || true
  echo "deploy: rolled back; failed tree kept at $FAILED_DIR" >&2
  exit 1
fi
echo "deploy: manifest match (bots/ and memory preserved)"

had_patrol=0
grep -Eq '^bots/[^ ]*/patrol\.json ' "$before" && had_patrol=1

start_at="$(date '+%Y-%m-%d %H:%M:%S')"
systemctl start "$SERVICE"

# 起動確認: Login success と patrol設定読み込みをジャーナルで待つ
deadline=$((SECONDS + 120))
login_ok=0
patrol_ok=0
while [ "$SECONDS" -lt "$deadline" ]; do
  journal="$(journalctl -u "$SERVICE" --since "$start_at" --no-pager 2>/dev/null || true)"
  echo "$journal" | grep -q 'Login success' && login_ok=1
  echo "$journal" | grep -q 'patrol: config loaded' && patrol_ok=1
  if [ "$login_ok" = "1" ] && { [ "$had_patrol" = "0" ] || [ "$patrol_ok" = "1" ]; }; then
    break
  fi
  systemctl is-active --quiet "$SERVICE" || break
  sleep 5
done

systemctl is-active "$SERVICE" || {
  echo "deploy: service is not active after start" >&2
  journalctl -u "$SERVICE" --since "$start_at" --no-pager | tail -n 50 >&2 || true
  exit 1
}
[ "$login_ok" = "1" ] || {
  echo "deploy: Login success not seen within 120s" >&2
  journalctl -u "$SERVICE" --since "$start_at" --no-pager | tail -n 50 >&2 || true
  exit 1
}
if [ "$had_patrol" = "1" ] && [ "$patrol_ok" != "1" ]; then
  echo "deploy: patrol.json existed but 'patrol: config loaded' was not seen" >&2
  journalctl -u "$SERVICE" --since "$start_at" --no-pager | tail -n 50 >&2 || true
  exit 1
fi
[ "$had_patrol" = "1" ] && echo "deploy: ok (Login success, patrol config loaded)" || echo "deploy: ok (Login success)"
REMOTE

echo "deploy: done"
