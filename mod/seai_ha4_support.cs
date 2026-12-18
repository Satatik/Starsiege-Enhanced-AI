// HA4 Operation Jailbreak adapter. Loaded after its isolated controller.
// Artillery and recovery remain script-owned: observe only, never issue orders.
$SEAI4Boot::generation++;
$SEAI4Boot::pending = false;

function SEAI4::bootLog(%stage)
{
   fileWrite("seai-ha4-startup.log", append, getDate(1), " stage=" @ %stage @
      " mission=" @ $server::Mission @ " player=" @ $thePlayer);
}

function SEAI4::requestStart(%source)
{
   SEAI4::bootLog(%source);
   if (SEAIHA4::validContext() || $SEAI4Boot::pending)
      return;
   $SEAI4Boot::generation++;
   $SEAI4Boot::pending = true;
   $SEAI4Boot::mission = $server::Mission;
   $SEAI4Boot::file = $server::MissionFileName;
   schedule("SEAI4::tryStart(" @ $SEAI4Boot::generation @ ", 0);", 1);
}

function SEAI4::tryStart(%generation, %attempt)
{
   if (!$SEAI4Boot::pending || %generation != $SEAI4Boot::generation)
      return;
   if ($server::Mission != $SEAI4Boot::mission ||
       $server::MissionFileName != $SEAI4Boot::file || $missionFailed)
   {
      $SEAI4Boot::pending = false;
      SEAI4::bootLog("context_changed");
      return;
   }
   // Never resolve simulation objects until HA4 has assigned its player.
   if ($thePlayer > 0 && isObject($thePlayer) &&
       playerManager::vehicleIdToPlayerNum($thePlayer) == $thePlayerNum)
   {
      SEAIHA4::start();
      if (SEAIHA4::validContext())
      {
         $SEAI4Boot::pending = false;
         SEAI4::start();
         SEAI4::bootLog("started");
         return;
      }
   }
   if (%attempt >= 29)
   {
      $SEAI4Boot::pending = false;
      SEAI4::bootLog("startup_timeout");
      return;
   }
   schedule("SEAI4::tryStart(" @ %generation @ ", " @ (%attempt + 1) @ ");", 1);
}

function SEAI4World::missionAllyRisk(%shooter, %target, %radius, %blast)
{
   %risk = SEAI4World::allyBlocks(%shooter, %target, getObjectId($tac), %radius, %blast);
   if (%risk)
      return %risk;
   %risk = SEAI4World::allyBlocks(%shooter, %target, getObjectId($art1), %radius, %blast);
   if (%risk)
      return %risk;
   %risk = SEAI4World::allyBlocks(%shooter, %target, getObjectId($art2), %radius, %blast);
   if (%risk)
      return %risk;
   return SEAI4World::allyBlocks(%shooter, %target, getObjectId($art3), %radius, %blast);
}

function SEAI4Lane::ally(%index)
{
   if (%index == 0) return $SEAIHA4::player;
   if (%index <= 3) return $SEAIHA4::mate[%index];
   if (%index == 4) return getObjectId($tac);
   if (%index == 5) return getObjectId($art1);
   if (%index == 6) return getObjectId($art2);
   if (%index == 7) return getObjectId($art3);
   return 0;
}

function SEAI4::endMission(%reason)
{
   $SEAI4Boot::pending = false;
   $SEAI4Boot::generation++;
   SEAI4::stop(%reason);
   SEAIHA4::stop(%reason);
}

// Stock recovery grants inventory only ten seconds later in youWin(). Esc to
// successful debrief can cancel that timer. Grant at recovery acceptance, then
// suppress only this mission instance's duplicate delayed/debug win awards.
function SEAI4::resetRewards()
{
   $SEAI4Rewards::granted = false;
}

function SEAI4::awardRewards(%source)
{
   if ($SEAI4Rewards::granted)
      return;
   $SEAI4Rewards::granted = true;
   updatePlanetInventory("ha4");
   fileWrite("seai-ha4-rewards.log", append, getDate(1), " award=ha4 source=" @ %source);
}
