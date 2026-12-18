// Shared Human campaign adapter. Mission metadata is set by the verified installer.
$SEAIHumanBoot::generation++;
$SEAIHumanBoot::pending = false;
$SEAIHumanBoot::playerReady = false;
$SEAIHumanBoot::player = 0;
$SEAIHumanBoot::finished = false;
$SEAIHumanBoot::released = false;
$SEAIHumanBoot::allyCount = 0;

function SEAIHumanBoot::capturePlayer(%number)
{
   $SEAIHumanBoot::playerNum = %number;
   $SEAIHumanBoot::playerReady = true;
}

function SEAIHumanBoot::requestStart()
{
   if ($SEAIHumanBoot::finished || $SEAIHumanBoot::pending || SEAIHC::validContext()) return;
   $SEAIHumanBoot::pending = true;
   $SEAIHumanBoot::mission = $server::Mission;
   $SEAIHumanBoot::file = $server::MissionFileName;
   schedule("SEAIHumanBoot::tryStart(" @ $SEAIHumanBoot::generation @ ", 0);", 1);
}

function SEAIHumanBoot::tryStart(%generation, %attempt)
{
   if (%generation != $SEAIHumanBoot::generation || !$SEAIHumanBoot::pending) return;
   if (!$SEAIHumanBoot::released)
   {
      $SEAIHumanBoot::pending = false;
      return;
   }
   if ($SEAIHumanBoot::finished || $server::Mission != $SEAIHumanBoot::code ||
       $server::Mission != $SEAIHumanBoot::mission || $server::MissionFileName != $SEAIHumanBoot::file)
   {
      $SEAIHumanBoot::pending = false;
      return;
   }
   if ($SEAIHumanBoot::playerReady)
   {
      %player = playerManager::playerNumToVehicleId($SEAIHumanBoot::playerNum);
      if (%player > 0 && isObject(%player) &&
          playerManager::vehicleIdToPlayerNum(%player) == $SEAIHumanBoot::playerNum)
      {
         $SEAIHumanBoot::player = %player;
         if (getObjectId("PlayerSquad/SquadMate1") <= 0 &&
             getObjectId("PlayerSquad/SquadMate2") <= 0 && getObjectId("PlayerSquad/SquadMate3") <= 0)
         {
            $SEAIHumanBoot::pending = false;
            return;
         }
         SEAIHC::start();
         if (SEAIHC::validContext())
         {
            $SEAIHumanBoot::pending = false;
            SEAIHuman::start();
            SEAIHuman::log("action=campaign_ready mission=" @ $SEAIHumanBoot::code);
            return;
         }
      }
   }
   if (%attempt >= 59)
   {
      $SEAIHumanBoot::pending = false;
      SEAIHC::log("event=start_rejected reason=campaign_start_timeout");
      return;
   }
   schedule("SEAIHumanBoot::tryStart(" @ %generation @ ", " @ (%attempt + 1) @ ");", 1);
}

function SEAIHumanBoot::release()
{
   $SEAIHumanBoot::released = true;
   SEAIHumanBoot::requestStart();
}

function SEAIHumanBoot::end(%reason)
{
   $SEAIHumanBoot::pending = false;
   $SEAIHumanBoot::generation++;
   SEAIHuman::stop(%reason);
   SEAIHC::stop(%reason);
   $SEAIHumanBoot::finished = true;
}

// Preserve the final mission's scripted guard/cinematic ownership permanently.
function SEAIHumanBoot::scriptedTakeover()
{
   if ($SEAIHumanBoot::finished) return;
   // A safety veto belongs to this controller. Do not strand a story-owned
   // guard with our HoldFire flag after the controller stops polling it.
   for (%slot = 1; %slot <= 3; %slot++)
   {
      if (SEAIHumanWorld::member(%slot) && $SEAIHuman::safetyHold[%slot] &&
          !$SEAIHuman::manualHold[%slot])
      {
         order($SEAIHuman::id[%slot], HoldFire, False);
         $SEAIHuman::safetyHold[%slot] = false;
      }
   }
   SEAIHumanBoot::end("mission_script_takeover");
   // stop() intentionally leaves consent fail-closed on sensor faults. Here
   // ownership explicitly returns to the stock mission, so remove that scope.
   SEAIHumanEngage::ownedDelete($SEAIHumanEngage::managedSet, "SEAIEngageManaged");
   $SEAIHumanEngage::managedSet = 0;
}

// Callback registry is used ONLY for friendly firing/movement clearance.
// It never supplies enemy sensor contacts, target candidates or permission.
function SEAIHumanBoot::remember(%id)
{
   if (%id <= 0 || $SEAIHumanBoot::allyCount >= 512) return;
   if ($SEAIHumanBoot::seen[%id] == $SEAIHumanBoot::generation) return;
   $SEAIHumanBoot::seen[%id] = $SEAIHumanBoot::generation;
   $SEAIHumanBoot::actors[$SEAIHumanBoot::allyCount] = %id;
   $SEAIHumanBoot::allyCount++;
}

function SEAIHumanBoot::forget(%id)
{
   $SEAIHumanBoot::dead[%id] = $SEAIHumanBoot::generation;
}

function SEAIHumanLane::ally(%index)
{
   if (%index == 0) return $SEAIHC::player;
   if (%index <= 3) return $SEAIHC::mate[%index];
   %id = $SEAIHumanBoot::actors[%index - 4];
   if (%id <= 0 || !isObject(%id) || $SEAIHumanBoot::dead[%id] == $SEAIHumanBoot::generation ||
       SEAIHC::isDead(%id) || getTeam(%id) != getTeam($SEAIHC::player)) return 0;
   return %id;
}

function SEAIHumanWorld::missionAllyRisk(%shooter, %target, %radius, %blast)
{
   for (%i = 4; %i < 4 + $SEAIHumanBoot::allyCount; %i++)
   {
      %risk = SEAIHumanWorld::allyBlocks(%shooter, %target, SEAIHumanLane::ally(%i), %radius, %blast);
      if (%risk) return %risk;
   }
   return false;
}
