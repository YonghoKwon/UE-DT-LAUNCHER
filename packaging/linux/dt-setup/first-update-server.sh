(A=ue-dt-server-rhel84.tar.gz; S=@SERVER_BUNDLE_SHA256@; M="서버 번들이 없습니다 · ~/uedt-upload/$A"
f(){ printf "%s\n" "$1" >&2; exit 1; }; cd "$HOME/uedt-upload" 2>/dev/null || f "$M"
[ ! -L "$A" ] || f "링크는 사용할 수 없습니다 · 원본 파일을 다시 올리세요"; [ -f "$A" ] || f "$M"
[[ $S =~ ^[0-9a-fA-F]{64}$ ]] || f "SHA-256 형식이 잘못됐습니다 · 가이드의 완성된 블록을 실행하세요"
umask 077; D=$(mktemp -d "$HOME/.uedt-boot.XXXXXX") || exit; trap 'rm -rf -- "$D"' EXIT; U=$D/u
cp -P -- "$A" "$D/a" && [ ! -L "$D/a" ] || f "번들 사본을 확인할 수 없습니다 · 원본을 다시 올리세요"
printf "%s  %s\n" "$S" "$D/a" | sha256sum -c --status || f "SHA-256이 다릅니다 · 가이드와 파일을 확인하세요"
tar -xOzf "$D/a" "${A%.tar.gz}/tools/uedt-server">"$U" && chmod 700 "$U" && "$U" update --code "$S")
