# Windows lab

The tests of [`lab/`](../compose.yaml) against real Windows: one Windows Server 2025 guest that is the domain controller, the file server and the SQL Server. The tests run in an Alpine container, or inside the guest.

The guest has no address that anything else can reach. It connects out over SSH to the `tunnel` container and offers its ports there, so to the tests that container is the server. That works with QEMU's user network, where `10.0.2.2` is the host. With another virtual machine program, change that address in `iso/bootstrap.ps1`.

Everything is throwaway: the passwords are in the scripts, and the guest is a 180-day evaluation. Setting it up needs about 25 GB of disk and an hour, mostly waiting.

This lab uses the same subnet as the Samba lab. Stop that one first with `docker compose down -v` in `lab/`.

## Set up the guest

1. Download the Windows Server 2025 evaluation ISO from the Microsoft Evaluation Center to a work folder outside the repository.

2. Make the keys and an ISO that installs Windows without questions. `TIMEZONE` is this computer's time zone as Windows names it. If it is wrong, Kerberos refuses the guest's clock.

   ```bash
   cd lab/windows
   WORK=~/domainlogon-windows; export KEYS=$WORK/keys
   mkdir -p $KEYS $WORK/out
   ssh-keygen -q -t ed25519 -N '' -f $KEYS/tunnel_key
   ssh-keygen -q -t ed25519 -N '' -f $KEYS/admin_key
   docker build -t domainlogon-windows-iso iso
   docker run --rm -e PORT=29705 -e TIMEZONE="Eastern Standard Time" -v $WORK/server2025.iso:/source.iso:ro \
     -v $KEYS:/keys:ro -v $WORK/out:/out domainlogon-windows-iso
   ```

3. Start the tunnel, then boot a new virtual machine from `$WORK/out/domainlogon-windows.iso`. It needs UEFI, 8 GB of memory, a 64 GB SATA disk and an Intel e1000e network card, because Windows has drivers for those. It wipes the disk.

   ```bash
   docker compose up -d --build
   until ./guest.sh hostname; do sleep 10; done
   ```

4. Copy the scripts and run them in this order. Steps 1 and 2 restart the guest. Wait after each until `./guest.sh '(Get-ADDomain).DNSRoot; Test-Path \\dc1\sysvol'` prints `corp.test` and `True`, which takes a few minutes after step 1.

   ```bash
   ./guest.sh 'mkdir C:\lab | Out-Null'
   for file in *.ps1 ../sql/init.sql; do ./guest.sh "\$input | Set-Content C:\\lab\\$(basename $file)" < $file; done

   step() { ./guest.sh "powershell -ExecutionPolicy Bypass -File C:\\lab\\$1 $2"; }
   step domain.ps1
   step services.ps1
   step as-administrator.ps1 'C:\lab\dfs.ps1'
   step sql.ps1
   ```

5. Make the keytab and the ticket cache that some tests read. The ticket cache lasts 10 hours, so repeat this on another day.

   ```bash
   docker compose exec tunnel sh /keytabs.sh
   ```

## Run the tests

`KEYS` must be set as above.

```bash
docker compose run --rm --no-deps --build tests         # Alpine, about 8 minutes
docker compose run --rm --no-deps --build tests-plain   # plain Alpine image, no SQL
./native.sh                                   # on Windows itself, with the keytab and ticket cache from step 5
./native.sh -trait- Speed=Slow                # the same without the slow tests
```

From Alpine, the SSH tunnel takes most of the time. Don't measure speed there.

## Stop

Shut the guest down from inside. It ignores the power button while nobody is signed in.

```bash
./guest.sh 'shutdown /s /t 3'
docker compose down -v
```

To use it again, start the tunnel and the guest, wait until SQL Server runs as well (`(Get-Service MSSQLSERVER).Status`), then make the keytab again. The guest needs the keys but not the ISO. When you no longer need it, delete the virtual machine and the work folder.
