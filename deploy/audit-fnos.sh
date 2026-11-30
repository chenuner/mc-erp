#!/usr/bin/env bash
# fnOS 只读安全审计 v1
# 用法（在 NAS 上执行，不改配置、不装包、不联网上传）：
#   sudo bash audit-fnos.sh > fnos-audit.txt 2>&1
# 然后把 fnos-audit.txt 发回分析。输出可能含主机名/IP，外发前自行脱敏。
set -u
export LC_ALL=C

h() { printf '\n===== %s =====\n' "$1"; }

echo "fnOS audit $(date -Is) host=$(hostname)"

h "1 系统身份"
cat /etc/os-release 2>/dev/null
uname -a
[ -f /etc/fnos-release ] && cat /etc/fnos-release

h "2 更新状态"
echo "可升级包数: $(apt-get -s -o Debug::NoLocking=1 upgrade 2>/dev/null | grep -c '^Inst ')"
apt-get -s -o Debug::NoLocking=1 upgrade 2>/dev/null | grep '^Inst ' | head -30

h "3 apt 源"
grep -rhE '^\s*(deb|deb-src)\s' /etc/apt/sources.list /etc/apt/sources.list.d/ 2>/dev/null
ls -l /etc/apt/trusted.gpg.d/ 2>/dev/null | head

h "4 包完整性（dpkg -V；输出=与包记录不一致的文件，/etc 配置改动属正常）"
dpkg -V 2>/dev/null | head -40
echo "非 ii/rc 状态的包:"
dpkg -l 2>/dev/null | awk 'NR>5 && $1!="ii" && $1!="rc" {print $1, $2}' | head -10

h "5 非包管理的可执行文件"
find /usr/local/bin /usr/local/sbin /opt /root -maxdepth 3 -type f -perm -u+x 2>/dev/null | head -40

h "6 已启用的 systemd 单元"
systemctl list-unit-files --state=enabled --no-pager 2>/dev/null | head -60

h "7 定时任务 / 计时器"
crontab -l 2>/dev/null
for f in /etc/crontab /etc/cron.d/*; do [ -f "$f" ] && { echo "--- $f"; cat "$f"; }; done
systemctl list-timers --all --no-pager 2>/dev/null | head -20
atq 2>/dev/null

h "8 账号与权限"
awk -F: '$3>=1000{print $1" uid="$3" home="$6" shell="$7}' /etc/passwd
awk -F: '$3==0{print "uid0: "$1}' /etc/passwd
awk -F: '$2==""{print "无密码: "$1}' /etc/shadow 2>/dev/null
grep -R 'NOPASSWD' /etc/sudoers /etc/sudoers.d/ 2>/dev/null
find /root /home -maxdepth 3 -name authorized_keys -exec sh -c 'echo "--- $1"; cat "$1"' _ {} \; 2>/dev/null
[ -f /etc/ld.so.preload ] && { echo "ld.so.preload:"; cat /etc/ld.so.preload; }

h "9 监听与连接"
ss -tulpn 2>/dev/null
echo "--- established ---"
ss -tnp state established 2>/dev/null | head -40

h "10 防火墙 / 路由 / DNS / 代理"
nft list ruleset 2>/dev/null | head -40
iptables -S 2>/dev/null | head -30
ufw status verbose 2>/dev/null
ip route
cat /etc/resolv.conf
env | grep -i proxy

h "11 SMB / NFS / SSH / 进程"
testparm -s 2>/dev/null | head -60
cat /etc/exports 2>/dev/null
exportfs -v 2>/dev/null
[ -f /etc/ssh/sshd_config ] && grep -E '^\s*(PermitRootLogin|PasswordAuthentication|PubkeyAuthentication|Port)' /etc/ssh/sshd_config
ps -eo pid,user,etime,cmd --sort=-etime 2>/dev/null | head -25

h "12 可疑迹象"
ls -la /tmp /dev/shm 2>/dev/null | head -30
ps -eo pid,user,cmd 2>/dev/null | grep -E '/tmp/|/dev/shm/|base64 -d' | grep -v grep
grep -R 'curl.*sh\|wget.*sh' /etc/cron* /var/spool/cron 2>/dev/null | head

h "13 登录与错误日志"
last -n 10 2>/dev/null
lastb -n 5 2>/dev/null
journalctl -p err -S -14days --no-pager 2>/dev/null | tail -30

h "14 固件 / 安全启动"
mokutil --sb-state 2>/dev/null
dmidecode -s bios-version 2>/dev/null
dmidecode -s board-product-name 2>/dev/null

h "15 Docker（如有）"
docker ps --format '{{.Names}}\t{{.Image}}\t{{.Ports}}' 2>/dev/null | head -20

h "16 存储池"
lsblk -o NAME,SIZE,FSTYPE,MOUNTPOINT 2>/dev/null
df -hT 2>/dev/null | head -20

echo
echo "审计完成。"
