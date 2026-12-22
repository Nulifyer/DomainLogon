# Step 3, DFS: a namespace of this server, with the same links as lab/dc, and one of the domain.
# The service must have started after the computer got its second name, so restart before this step.
$ErrorActionPreference = 'Stop'
New-DfsnRoot -Path \\dc1.corp.test\dfs -TargetPath \\dc1.corp.test\dfs -Type Standalone | Out-Null
New-DfsnRoot -Path \\corp.test\public -TargetPath \\dc1.corp.test\public -Type DomainV2 | Out-Null
New-DfsnFolder -Path \\dc1.corp.test\dfs\data -TargetPath \\files1.corp.test\data | Out-Null
New-DfsnFolder -Path \\dc1.corp.test\dfs\folder\secure -TargetPath \\files1\secure | Out-Null
New-DfsnFolder -Path \\dc1.corp.test\dfs\replicated -TargetPath \\files1.corp.test\data | Out-Null
New-DfsnFolderTarget -Path \\dc1.corp.test\dfs\replicated -TargetPath \\gone.corp.test\data -ReferralPriorityClass GlobalHigh | Out-Null
New-DfsnFolder -Path \\dc1.corp.test\dfs\broken -TargetPath \\gone.corp.test\data | Out-Null
New-DfsnFolder -Path \\corp.test\public\data -TargetPath \\files1.corp.test\data | Out-Null
New-DfsnFolder -Path \\dc1.corp.test\dfs\loop -TargetPath \\dc1.corp.test\dfs\loop | Out-Null
