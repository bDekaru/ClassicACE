SET FOREIGN_KEY_CHECKS=0;

DROP TABLE IF EXISTS `cook_book`;
CREATE TABLE `cook_book` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this cook book instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `source_W_C_I_D` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of the source object for this recipe',
  `target_W_C_I_D` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of the target object for this recipe',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `recipe_source_target_uidx` (`recipe_Id`,`source_W_C_I_D`,`target_W_C_I_D`),
  KEY `source_idx` (`source_W_C_I_D`),
  KEY `target_idx` (`target_W_C_I_D`),
  CONSTRAINT `cookbook_recipe` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Cook Book for Recipes';

DROP TABLE IF EXISTS `dat_character_title`;
CREATE TABLE `dat_character_title` (
  `id` int(10) unsigned NOT NULL COMMENT 'Title id as sent to the client (the CharacterTitle enum value)',
  `name` varchar(255) NOT NULL COMMENT 'Name in the title enum mapper, e.g. ID_CharacterTitle_Adventurer',
  `text` text NOT NULL COMMENT 'Display text',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `name_UNIQUE` (`name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Character titles of the portal and language dats';

DROP TABLE IF EXISTS `dat_chargen`;
CREATE TABLE `dat_chargen` (
  `id` int(10) unsigned NOT NULL COMMENT 'Always 1: one row for the whole record',
  `attribute_Credits` int(10) unsigned NOT NULL COMMENT 'Attribute credits of every heritage group',
  `skill_Credits` int(10) unsigned NOT NULL COMMENT 'Skill credits of every heritage group',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat character generation credits';

DROP TABLE IF EXISTS `dat_chargen_heritage_skill_override`;
CREATE TABLE `dat_chargen_heritage_skill_override` (
  `heritage_Group` int(10) unsigned NOT NULL COMMENT 'HeritageGroup',
  `skill_Id` int(10) unsigned NOT NULL COMMENT 'Skill',
  `trained_Cost` int(11) NOT NULL COMMENT 'Credits to train the skill, instead of dat_skill.trained_Cost',
  `specialized_Cost` int(11) NOT NULL COMMENT 'Credits to specialize the skill, trained cost included (as in dat_skill)',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`heritage_Group`,`skill_Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat character generation skill costs of a heritage group';

DROP TABLE IF EXISTS `dat_chargen_template`;
CREATE TABLE `dat_chargen_template` (
  `heritage_Group` int(10) unsigned NOT NULL COMMENT 'HeritageGroup',
  `id` int(10) unsigned NOT NULL COMMENT 'Template index of the heritage group: 0, 1, 2, ... without gaps',
  `name` varchar(255) NOT NULL,
  `icon_Id` int(10) unsigned NOT NULL,
  `title` int(10) unsigned NOT NULL COMMENT 'CharacterTitle',
  `strength` int(10) unsigned NOT NULL,
  `endurance` int(10) unsigned NOT NULL,
  `coordination` int(10) unsigned NOT NULL,
  `quickness` int(10) unsigned NOT NULL,
  `focus` int(10) unsigned NOT NULL,
  `self` int(10) unsigned NOT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`heritage_Group`,`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat character generation templates';

DROP TABLE IF EXISTS `dat_chargen_template_skill`;
CREATE TABLE `dat_chargen_template_skill` (
  `heritage_Group` int(10) unsigned NOT NULL COMMENT 'HeritageGroup',
  `template_Id` int(10) unsigned NOT NULL COMMENT 'dat_chargen_template.id',
  `skill_Id` int(10) unsigned NOT NULL COMMENT 'Skill',
  `advancement_Class` int(10) unsigned NOT NULL COMMENT 'SkillAdvancementClass: 2 Trained or 3 Specialized',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`heritage_Group`,`template_Id`,`skill_Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat character generation template skills';

DROP TABLE IF EXISTS `dat_skill`;
CREATE TABLE `dat_skill` (
  `id` int(10) unsigned NOT NULL COMMENT 'Unique Id of this Skill',
  `name` text NOT NULL,
  `description` text NOT NULL,
  `icon_Id` int(10) unsigned NOT NULL,
  `trained_Cost` int(11) NOT NULL COMMENT 'Skill credits to train',
  `specialized_Cost` int(11) NOT NULL COMMENT 'Total skill credits to specialize, including the trained cost',
  `category` int(10) unsigned NOT NULL COMMENT '1 = combat, 2 = other, 3 = magic',
  `chargen_Use` int(10) unsigned NOT NULL,
  `min_Level` int(10) unsigned NOT NULL COMMENT '1 = usable untrained, 2 = trained or specialized needed',
  `formula_W` int(10) unsigned NOT NULL COMMENT 'Skill formula: (attr1 * x + attr2 * y) / z + w',
  `formula_X` int(10) unsigned NOT NULL,
  `formula_Y` int(10) unsigned NOT NULL,
  `formula_Z` int(10) unsigned NOT NULL,
  `formula_Attr1` int(10) unsigned NOT NULL,
  `formula_Attr2` int(10) unsigned NOT NULL,
  `upper_Bound` double NOT NULL,
  `lower_Bound` double NOT NULL,
  `learn_Mod` double NOT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat skill table';

DROP TABLE IF EXISTS `dat_spell`;
CREATE TABLE `dat_spell` (
  `id` int(10) unsigned NOT NULL COMMENT 'Unique Id of this Spell',
  `name` text NOT NULL,
  `description` text NOT NULL,
  `school` int(10) unsigned NOT NULL COMMENT 'MagicSchool',
  `icon_Id` int(10) unsigned NOT NULL,
  `category` int(10) unsigned NOT NULL COMMENT 'SpellCategory: spells of one category do not stack',
  `bitfield` int(10) unsigned NOT NULL COMMENT 'SpellFlags',
  `base_Mana` int(10) unsigned NOT NULL,
  `base_Range_Constant` float NOT NULL,
  `base_Range_Mod` float NOT NULL,
  `power` int(10) unsigned NOT NULL COMMENT 'Tells the strongest spell of a category',
  `spell_Economy_Mod` float NOT NULL,
  `formula_Version` int(10) unsigned NOT NULL COMMENT 'How the taper slots of the formula are randomized per account',
  `component_Loss` float NOT NULL COMMENT 'Burn rate of the components',
  `meta_Spell_Type` int(10) unsigned NOT NULL COMMENT 'SpellType: which group of the spell table columns the server reads',
  `meta_Spell_Id` int(10) unsigned NOT NULL,
  `duration` double DEFAULT NULL COMMENT 'Enchantment and FellowEnchantment only',
  `degrade_Modifier` float DEFAULT NULL COMMENT 'Enchantment and FellowEnchantment only',
  `degrade_Limit` float DEFAULT NULL COMMENT 'Enchantment and FellowEnchantment only',
  `portal_Lifetime` double DEFAULT NULL COMMENT 'PortalSummon only',
  `component_1` int(10) unsigned DEFAULT NULL COMMENT 'Formula: id of a component of the dat spell component table, empty slots are NULL and only the last slots may be empty',
  `component_2` int(10) unsigned DEFAULT NULL,
  `component_3` int(10) unsigned DEFAULT NULL,
  `component_4` int(10) unsigned DEFAULT NULL,
  `component_5` int(10) unsigned DEFAULT NULL,
  `component_6` int(10) unsigned DEFAULT NULL,
  `component_7` int(10) unsigned DEFAULT NULL,
  `component_8` int(10) unsigned DEFAULT NULL,
  `caster_Effect` int(10) unsigned NOT NULL COMMENT 'PlayScript',
  `target_Effect` int(10) unsigned NOT NULL COMMENT 'PlayScript',
  `fizzle_Effect` int(10) unsigned NOT NULL COMMENT 'PlayScript',
  `recovery_Interval` double NOT NULL,
  `recovery_Amount` float NOT NULL,
  `display_Order` int(10) unsigned NOT NULL COMMENT 'Sort order in the client spell list',
  `non_Component_Target_Type` int(10) unsigned NOT NULL COMMENT 'ItemType',
  `mana_Mod` int(10) unsigned NOT NULL COMMENT 'Additional mana cost per target',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat spell table';

DROP TABLE IF EXISTS `dat_spell_set_spell`;
CREATE TABLE `dat_spell_set_spell` (
  `set_Id` int(10) unsigned NOT NULL COMMENT 'EquipmentSet',
  `tier` int(10) unsigned NOT NULL COMMENT 'Piece count (or sum of item levels) at which the spells start to be active',
  `position` int(10) unsigned NOT NULL COMMENT 'Order of the spell within the tier, from 0',
  `spell_Id` int(10) unsigned NOT NULL COMMENT 'Id of a dat_spell row',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`set_Id`,`tier`,`position`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat spell table: the spells of each equipment set tier';

DROP TABLE IF EXISTS `dat_vital`;
CREATE TABLE `dat_vital` (
  `id` int(10) unsigned NOT NULL COMMENT 'PropertyAttribute2nd: MaxHealth, MaxStamina or MaxMana',
  `formula_W` int(10) unsigned NOT NULL COMMENT 'Vital formula: (attr1 * x + attr2 * y) / z + w',
  `formula_X` int(10) unsigned NOT NULL,
  `formula_Y` int(10) unsigned NOT NULL,
  `formula_Z` int(10) unsigned NOT NULL,
  `formula_Attr1` int(10) unsigned NOT NULL COMMENT 'PropertyAttribute',
  `formula_Attr2` int(10) unsigned NOT NULL COMMENT 'PropertyAttribute',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat vital table';

DROP TABLE IF EXISTS `dat_xp_attribute`;
CREATE TABLE `dat_xp_attribute` (
  `rank` int(10) unsigned NOT NULL COMMENT 'Rank: the number of times the attribute has been raised; rank 0 is not raised',
  `total_Xp` int(10) unsigned NOT NULL COMMENT 'Total XP spent on an attribute to reach this rank (the cost of the next point is the difference to the previous rank)',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`rank`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat XP table: attribute ranks';

DROP TABLE IF EXISTS `dat_xp_level`;
CREATE TABLE `dat_xp_level` (
  `level` int(10) unsigned NOT NULL COMMENT 'Character level',
  `total_Xp` bigint(20) unsigned NOT NULL COMMENT 'Total XP needed to reach this level',
  `skill_Credits` int(10) unsigned NOT NULL COMMENT 'Skill credits granted at this level',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`level`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat XP table: character levels';

DROP TABLE IF EXISTS `dat_xp_specialized_skill`;
CREATE TABLE `dat_xp_specialized_skill` (
  `rank` int(10) unsigned NOT NULL COMMENT 'Rank: the number of times the specialized skill has been raised; rank 0 is not raised',
  `total_Xp` int(10) unsigned NOT NULL COMMENT 'Total XP spent on a specialized skill to reach this rank',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`rank`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat XP table: specialized skill ranks';

DROP TABLE IF EXISTS `dat_xp_trained_skill`;
CREATE TABLE `dat_xp_trained_skill` (
  `rank` int(10) unsigned NOT NULL COMMENT 'Rank: the number of times the trained skill has been raised; rank 0 is not raised',
  `total_Xp` int(10) unsigned NOT NULL COMMENT 'Total XP spent on a trained skill to reach this rank',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`rank`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat XP table: trained skill ranks';

DROP TABLE IF EXISTS `dat_xp_vital`;
CREATE TABLE `dat_xp_vital` (
  `rank` int(10) unsigned NOT NULL COMMENT 'Rank: the number of times the vital has been raised; rank 0 is not raised',
  `total_Xp` int(10) unsigned NOT NULL COMMENT 'Total XP spent on a vital to reach this rank',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`rank`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_uca1400_ai_ci COMMENT='Portal dat XP table: vital ranks';

DROP TABLE IF EXISTS `encounter`;
CREATE TABLE `encounter` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Encounter',
  `landblock` int(11) NOT NULL COMMENT 'Landblock for this Encounter',
  `weenie_Class_Id` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of generator/object to spawn for Encounter',
  `cell_X` int(11) NOT NULL COMMENT 'CellX position of this Encounter',
  `cell_Y` int(11) NOT NULL COMMENT 'CellY position of this Encounter',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `landblock_cellx_celly_uidx` (`landblock`,`cell_X`,`cell_Y`),
  KEY `landblock_idx` (`landblock`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Encounters';

DROP TABLE IF EXISTS `event`;
CREATE TABLE `event` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Event',
  `name` varchar(255) NOT NULL COMMENT 'Unique Event of Quest',
  `start_Time` int(11) NOT NULL DEFAULT -1 COMMENT 'Unixtime of Event Start',
  `end_Time` int(11) NOT NULL DEFAULT -1 COMMENT 'Unixtime of Event End',
  `state` int(11) NOT NULL COMMENT 'State of Event (GameEventState)',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `name_UNIQUE` (`name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Events';

DROP TABLE IF EXISTS `exploration_sites`;
CREATE TABLE `exploration_sites` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this exploration site instance',
  `landblock` int(11) NOT NULL COMMENT 'Landblock for this exploration site',
  `level` int(10) unsigned NOT NULL COMMENT 'Level for this exploration site',
  `content_Description` text NOT NULL COMMENT 'What can be found at this exploration site',
  `min_Level` int(10) unsigned NOT NULL COMMENT 'Lowest character level this exploration site is offered to, 0 for no limit',
  `max_Level` int(10) unsigned NOT NULL COMMENT 'Highest character level this exploration site is offered to, 0 for no limit',
  `creature_Count` int(10) unsigned NOT NULL COMMENT 'The amount of creatures at this exploration site',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  KEY `level_idx` (`level`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci COMMENT='List of Exploration Sites';

DROP TABLE IF EXISTS `house_portal`;
CREATE TABLE `house_portal` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this House Portal',
  `house_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of House',
  `obj_Cell_Id` int(10) unsigned NOT NULL,
  `origin_X` float NOT NULL,
  `origin_Y` float NOT NULL,
  `origin_Z` float NOT NULL,
  `angles_W` float NOT NULL,
  `angles_X` float NOT NULL,
  `angles_Y` float NOT NULL,
  `angles_Z` float NOT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `house_Id_UNIQUE` (`house_Id`,`obj_Cell_Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='House Portal Destinations';

DROP TABLE IF EXISTS `landblock_description`;
CREATE TABLE `landblock_description` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this landblock description instance',
  `landblock` int(11) NOT NULL,
  `name` text NOT NULL,
  `is_Dungeon` bit(1) NOT NULL,
  `has_Dungeon` bit(1) NOT NULL,
  `directions` text NOT NULL,
  `reference` text NOT NULL,
  `macro_Region` text NOT NULL,
  `micro_Region` text NOT NULL,
  `heritage_Influence` tinyint(3) unsigned NOT NULL DEFAULT 7 COMMENT 'HeritageInfluence flags: 1 Aluvian, 2 Gharundim, 4 Sho',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  KEY `landblock_idx` (`landblock`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

DROP TABLE IF EXISTS `landblock_instance`;
CREATE TABLE `landblock_instance` (
  `guid` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Instance',
  `landblock` int(11) GENERATED ALWAYS AS (`obj_Cell_Id` >> 16) VIRTUAL,
  `weenie_Class_Id` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of object to spawn',
  `obj_Cell_Id` int(10) unsigned NOT NULL,
  `origin_X` float NOT NULL,
  `origin_Y` float NOT NULL,
  `origin_Z` float NOT NULL,
  `angles_W` float NOT NULL,
  `angles_X` float NOT NULL,
  `angles_Y` float NOT NULL,
  `angles_Z` float NOT NULL,
  `is_Link_Child` bit(1) NOT NULL COMMENT 'Is this a child link for any other instances?',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`guid`),
  KEY `instance_landblock_idx` (`landblock`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Weenie Instances for each Landblock';

DROP TABLE IF EXISTS `landblock_instance_link`;
CREATE TABLE `landblock_instance_link` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Instance Link',
  `parent_GUID` int(10) unsigned NOT NULL COMMENT 'GUID of parent instance',
  `child_GUID` int(10) unsigned NOT NULL COMMENT 'GUID of child instance',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `parent_child_uidx` (`parent_GUID`,`child_GUID`),
  KEY `child_idx` (`child_GUID`),
  CONSTRAINT `instance_link` FOREIGN KEY (`parent_GUID`) REFERENCES `landblock_instance` (`guid`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Weenie Instance Links';

DROP TABLE IF EXISTS `points_of_interest`;
CREATE TABLE `points_of_interest` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this POI',
  `name` text NOT NULL COMMENT 'Name for POI',
  `weenie_Class_Id` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of portal weenie to reference for destination of POI',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `name_UNIQUE` (`name`(100))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Points of Interest for @telepoi command';

DROP TABLE IF EXISTS `quest`;
CREATE TABLE `quest` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Quest',
  `name` varchar(255) NOT NULL COMMENT 'Unique Name of Quest',
  `min_Delta` int(10) unsigned NOT NULL COMMENT 'Minimum time between Quest completions',
  `max_Solves` int(11) NOT NULL COMMENT 'Maximum number of times Quest can be completed',
  `message` text DEFAULT NULL COMMENT 'Quest solved text - unused?',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  UNIQUE KEY `name_UNIQUE` (`name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Quests';

DROP TABLE IF EXISTS `recipe`;
CREATE TABLE `recipe` (
  `id` int(10) unsigned NOT NULL COMMENT 'Unique Id of this Recipe',
  `unknown_1` int(10) unsigned NOT NULL,
  `skill` int(10) unsigned NOT NULL,
  `difficulty` int(10) unsigned NOT NULL,
  `salvage_Type` int(10) unsigned NOT NULL,
  `success_W_C_I_D` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of object to create upon successful application of this recipe',
  `success_Amount` int(10) unsigned NOT NULL COMMENT 'Amount of objects to create upon successful application of this recipe',
  `success_Message` text DEFAULT NULL,
  `fail_W_C_I_D` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of object to create upon failing application of this recipe',
  `fail_Amount` int(10) unsigned NOT NULL COMMENT 'Amount of objects to create upon failing application of this recipe',
  `fail_Message` text DEFAULT NULL,
  `success_Destroy_Source_Chance` double NOT NULL,
  `success_Destroy_Source_Amount` int(10) unsigned NOT NULL,
  `success_Destroy_Source_Message` text DEFAULT NULL,
  `success_Destroy_Target_Chance` double NOT NULL,
  `success_Destroy_Target_Amount` int(10) unsigned NOT NULL,
  `success_Destroy_Target_Message` text DEFAULT NULL,
  `fail_Destroy_Source_Chance` double NOT NULL,
  `fail_Destroy_Source_Amount` int(10) unsigned NOT NULL,
  `fail_Destroy_Source_Message` text DEFAULT NULL,
  `fail_Destroy_Target_Chance` double NOT NULL,
  `fail_Destroy_Target_Amount` int(10) unsigned NOT NULL,
  `fail_Destroy_Target_Message` text DEFAULT NULL,
  `data_Id` int(10) unsigned NOT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipes';

DROP TABLE IF EXISTS `recipe_mod`;
CREATE TABLE `recipe_mod` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `executes_On_Success` bit(1) NOT NULL,
  `health` int(11) NOT NULL,
  `stamina` int(11) NOT NULL,
  `mana` int(11) NOT NULL,
  `unknown_7` bit(1) NOT NULL,
  `data_Id` int(11) NOT NULL,
  `unknown_9` int(11) NOT NULL,
  `instance_Id` int(11) NOT NULL,
  `weenie_Class_Id` int(11) NOT NULL DEFAULT 0,
  PRIMARY KEY (`id`),
  KEY `recipeId_Mod` (`recipe_Id`),
  CONSTRAINT `recipeId_Mod` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Mods';

DROP TABLE IF EXISTS `recipe_mods_bool`;
CREATE TABLE `recipe_mods_bool` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Mod_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe Mod',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` bit(1) NOT NULL,
  `enum` int(11) NOT NULL,
  `source` int(11) NOT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_mod_bool` (`recipe_Mod_Id`),
  CONSTRAINT `recipeId_mod_bool` FOREIGN KEY (`recipe_Mod_Id`) REFERENCES `recipe_mod` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Bool Mods';

DROP TABLE IF EXISTS `recipe_mods_d_i_d`;
CREATE TABLE `recipe_mods_d_i_d` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Mod_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe Mod',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` int(10) unsigned NOT NULL,
  `enum` int(11) NOT NULL,
  `source` int(11) NOT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_mod_did` (`recipe_Mod_Id`),
  CONSTRAINT `recipeId_mod_did` FOREIGN KEY (`recipe_Mod_Id`) REFERENCES `recipe_mod` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe DID Mods';

DROP TABLE IF EXISTS `recipe_mods_float`;
CREATE TABLE `recipe_mods_float` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Mod_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe Mod',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` double NOT NULL,
  `enum` int(11) NOT NULL,
  `source` int(11) NOT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_mod_float` (`recipe_Mod_Id`),
  CONSTRAINT `recipeId_mod_float` FOREIGN KEY (`recipe_Mod_Id`) REFERENCES `recipe_mod` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Float Mods';

DROP TABLE IF EXISTS `recipe_mods_i_i_d`;
CREATE TABLE `recipe_mods_i_i_d` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Mod_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe Mod',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` int(10) unsigned NOT NULL,
  `enum` int(11) NOT NULL,
  `source` int(11) NOT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_mod_iid` (`recipe_Mod_Id`),
  CONSTRAINT `recipeId_mod_iid` FOREIGN KEY (`recipe_Mod_Id`) REFERENCES `recipe_mod` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe IID Mods';

DROP TABLE IF EXISTS `recipe_mods_int`;
CREATE TABLE `recipe_mods_int` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Mod_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe Mod',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` int(11) NOT NULL,
  `enum` int(11) NOT NULL,
  `source` int(11) NOT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_mod_int` (`recipe_Mod_Id`),
  CONSTRAINT `recipeId_mod_int` FOREIGN KEY (`recipe_Mod_Id`) REFERENCES `recipe_mod` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Int Mods';

DROP TABLE IF EXISTS `recipe_mods_string`;
CREATE TABLE `recipe_mods_string` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Mod instance',
  `recipe_Mod_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe Mod',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` text DEFAULT NULL,
  `enum` int(11) NOT NULL,
  `source` int(11) NOT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_mod_string` (`recipe_Mod_Id`),
  CONSTRAINT `recipeId_mod_string` FOREIGN KEY (`recipe_Mod_Id`) REFERENCES `recipe_mod` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe String Mods';

DROP TABLE IF EXISTS `recipe_requirements_bool`;
CREATE TABLE `recipe_requirements_bool` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Requirement instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` bit(1) NOT NULL,
  `enum` int(11) NOT NULL,
  `message` text DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_req_bool` (`recipe_Id`),
  CONSTRAINT `recipeId_req_bool` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Bool Requirments';

DROP TABLE IF EXISTS `recipe_requirements_d_i_d`;
CREATE TABLE `recipe_requirements_d_i_d` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Requirement instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` int(10) unsigned NOT NULL,
  `enum` int(11) NOT NULL,
  `message` text DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_req_did` (`recipe_Id`),
  CONSTRAINT `recipeId_req_did` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe DID Requirments';

DROP TABLE IF EXISTS `recipe_requirements_float`;
CREATE TABLE `recipe_requirements_float` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Requirement instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` double NOT NULL,
  `enum` int(11) NOT NULL,
  `message` text DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_req_float` (`recipe_Id`),
  CONSTRAINT `recipeId_req_float` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Float Requirments';

DROP TABLE IF EXISTS `recipe_requirements_i_i_d`;
CREATE TABLE `recipe_requirements_i_i_d` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Requirement instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` int(10) unsigned NOT NULL,
  `enum` int(11) NOT NULL,
  `message` text DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_req_iid` (`recipe_Id`),
  CONSTRAINT `recipeId_req_iid` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe IID Requirments';

DROP TABLE IF EXISTS `recipe_requirements_int`;
CREATE TABLE `recipe_requirements_int` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Requirement instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` int(11) NOT NULL,
  `enum` int(11) NOT NULL,
  `message` text DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_req_int` (`recipe_Id`),
  CONSTRAINT `recipeId_req_int` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe Int Requirments';

DROP TABLE IF EXISTS `recipe_requirements_string`;
CREATE TABLE `recipe_requirements_string` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Recipe Requirement instance',
  `recipe_Id` int(10) unsigned NOT NULL COMMENT 'Unique Id of Recipe',
  `index` tinyint(4) NOT NULL,
  `stat` int(11) NOT NULL,
  `value` text DEFAULT NULL,
  `enum` int(11) NOT NULL,
  `message` text DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `recipeId_req_string` (`recipe_Id`),
  CONSTRAINT `recipeId_req_string` FOREIGN KEY (`recipe_Id`) REFERENCES `recipe` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Recipe String Requirments';

DROP TABLE IF EXISTS `spell`;
CREATE TABLE `spell` (
  `id` int(10) unsigned NOT NULL COMMENT 'Unique Id of this Spell',
  `stat_Mod_Type` int(10) unsigned DEFAULT NULL,
  `stat_Mod_Key` int(10) unsigned DEFAULT NULL,
  `stat_Mod_Val` float DEFAULT NULL,
  `e_Type` int(10) unsigned DEFAULT NULL,
  `base_Intensity` int(11) DEFAULT NULL,
  `variance` int(11) DEFAULT NULL,
  `wcid` int(10) unsigned DEFAULT NULL,
  `num_Projectiles` int(11) DEFAULT NULL,
  `num_Projectiles_Variance` int(11) DEFAULT NULL,
  `spread_Angle` float DEFAULT NULL,
  `vertical_Angle` float DEFAULT NULL,
  `default_Launch_Angle` float DEFAULT NULL,
  `non_Tracking` bit(1) DEFAULT NULL,
  `create_Offset_Origin_X` float DEFAULT NULL,
  `create_Offset_Origin_Y` float DEFAULT NULL,
  `create_Offset_Origin_Z` float DEFAULT NULL,
  `padding_Origin_X` float DEFAULT NULL,
  `padding_Origin_Y` float DEFAULT NULL,
  `padding_Origin_Z` float DEFAULT NULL,
  `dims_Origin_X` float DEFAULT NULL,
  `dims_Origin_Y` float DEFAULT NULL,
  `dims_Origin_Z` float DEFAULT NULL,
  `peturbation_Origin_X` float DEFAULT NULL,
  `peturbation_Origin_Y` float DEFAULT NULL,
  `peturbation_Origin_Z` float DEFAULT NULL,
  `imbued_Effect` int(10) unsigned DEFAULT NULL,
  `slayer_Creature_Type` int(11) DEFAULT NULL,
  `slayer_Damage_Bonus` float DEFAULT NULL,
  `crit_Freq` double DEFAULT NULL,
  `crit_Multiplier` double DEFAULT NULL,
  `ignore_Magic_Resist` int(11) DEFAULT NULL,
  `elemental_Modifier` double DEFAULT NULL,
  `drain_Percentage` float DEFAULT NULL,
  `damage_Ratio` float DEFAULT NULL,
  `damage_Type` int(11) DEFAULT NULL,
  `boost` int(11) DEFAULT NULL,
  `boost_Variance` int(11) DEFAULT NULL,
  `source` int(11) DEFAULT NULL,
  `destination` int(11) DEFAULT NULL,
  `proportion` float DEFAULT NULL,
  `loss_Percent` float DEFAULT NULL,
  `source_Loss` int(11) DEFAULT NULL,
  `transfer_Cap` int(11) DEFAULT NULL,
  `max_Boost_Allowed` int(11) DEFAULT NULL,
  `transfer_Bitfield` int(10) unsigned DEFAULT NULL,
  `index` int(11) DEFAULT NULL,
  `link` int(11) DEFAULT NULL,
  `position_Obj_Cell_ID` int(10) unsigned DEFAULT NULL,
  `position_Origin_X` float DEFAULT NULL,
  `position_Origin_Y` float DEFAULT NULL,
  `position_Origin_Z` float DEFAULT NULL,
  `position_Angles_W` float DEFAULT NULL,
  `position_Angles_X` float DEFAULT NULL,
  `position_Angles_Y` float DEFAULT NULL,
  `position_Angles_Z` float DEFAULT NULL,
  `min_Power` int(11) DEFAULT NULL,
  `max_Power` int(11) DEFAULT NULL,
  `power_Variance` float DEFAULT NULL,
  `dispel_School` int(11) DEFAULT NULL,
  `align` int(11) DEFAULT NULL,
  `number` int(11) DEFAULT NULL,
  `number_Variance` float DEFAULT NULL,
  `dot_Duration` double DEFAULT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  CONSTRAINT `dat_spell_effect` FOREIGN KEY (`id`) REFERENCES `dat_spell` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Spell Table Extended Data';

DROP TABLE IF EXISTS `treasure_death`;
CREATE TABLE `treasure_death` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Treasure',
  `treasure_Type` int(10) unsigned NOT NULL COMMENT 'Type of Treasure for this instance',
  `tier` int(11) NOT NULL,
  `loot_Quality_Mod` float NOT NULL,
  `unknown_Chances` int(11) NOT NULL,
  `item_Chance` int(11) NOT NULL,
  `item_Min_Amount` int(11) NOT NULL,
  `item_Max_Amount` int(11) NOT NULL,
  `item_Treasure_Type_Selection_Chances` int(11) NOT NULL,
  `magic_Item_Chance` int(11) NOT NULL,
  `magic_Item_Min_Amount` int(11) NOT NULL,
  `magic_Item_Max_Amount` int(11) NOT NULL,
  `magic_Item_Treasure_Type_Selection_Chances` int(11) NOT NULL,
  `mundane_Item_Chance` int(11) NOT NULL,
  `mundane_Item_Min_Amount` int(11) NOT NULL,
  `mundane_Item_Max_Amount` int(11) NOT NULL,
  `mundane_Item_Type_Selection_Chances` int(11) NOT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  KEY `treasureType_idx` (`treasure_Type`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Death Treasure';

DROP TABLE IF EXISTS `treasure_gem_count`;
CREATE TABLE `treasure_gem_count` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT,
  `gem_Code` tinyint(3) unsigned NOT NULL,
  `tier` int(11) NOT NULL,
  `count` int(11) NOT NULL,
  `chance` float NOT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf16 COLLATE=utf16_uca1400_ai_ci;

DROP TABLE IF EXISTS `treasure_material_base`;
CREATE TABLE `treasure_material_base` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT,
  `material_Code` int(10) unsigned NOT NULL COMMENT 'Derived from PropertyInt.TsysMutationData',
  `tier` int(10) unsigned NOT NULL COMMENT 'Loot Tier',
  `probability` float NOT NULL,
  `material_Id` int(10) unsigned NOT NULL COMMENT 'MaterialType',
  PRIMARY KEY (`id`),
  KEY `tier` (`tier`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci;

DROP TABLE IF EXISTS `treasure_material_color`;
CREATE TABLE `treasure_material_color` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT,
  `material_Id` int(10) unsigned NOT NULL,
  `color_Code` int(10) unsigned NOT NULL,
  `palette_Template` int(10) unsigned NOT NULL,
  `probability` float NOT NULL,
  PRIMARY KEY (`id`),
  KEY `material_Id` (`material_Id`),
  KEY `tsys_Mutation_Color` (`color_Code`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci;

DROP TABLE IF EXISTS `treasure_material_groups`;
CREATE TABLE `treasure_material_groups` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT,
  `material_Group` int(10) unsigned NOT NULL COMMENT 'MaterialType Group',
  `tier` int(10) unsigned NOT NULL COMMENT 'Loot Tier',
  `probability` float NOT NULL,
  `material_Id` int(10) unsigned NOT NULL COMMENT 'MaterialType',
  PRIMARY KEY (`id`),
  KEY `tier` (`tier`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci;

DROP TABLE IF EXISTS `treasure_wielded`;
CREATE TABLE `treasure_wielded` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Treasure',
  `treasure_Type` int(10) unsigned NOT NULL COMMENT 'Type of Treasure for this instance',
  `weenie_Class_Id` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of Treasure to Generate',
  `palette_Id` int(10) unsigned NOT NULL COMMENT 'Palette Color of Object Generated',
  `unknown_1` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `shade` float NOT NULL COMMENT 'Shade of Object generated''s Palette',
  `stack_Size` int(11) NOT NULL DEFAULT 1 COMMENT 'Stack Size of object to create (-1 = infinite)',
  `stack_Size_Variance` float NOT NULL,
  `probability` float NOT NULL,
  `unknown_3` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `unknown_4` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `unknown_5` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `set_Start` bit(1) NOT NULL,
  `has_Sub_Set` bit(1) NOT NULL,
  `continues_Previous_Set` bit(1) NOT NULL,
  `unknown_9` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `unknown_10` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `unknown_11` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `unknown_12` int(10) unsigned NOT NULL COMMENT 'Always 0 in cache.bin',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`),
  KEY `treasureType_idx` (`treasure_Type`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Wielded Treasure';

DROP TABLE IF EXISTS `version`;
CREATE TABLE `version` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT,
  `base_Version` varchar(45) DEFAULT NULL,
  `patch_Version` varchar(45) DEFAULT NULL,
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Version Information';

DROP TABLE IF EXISTS `weenie`;
CREATE TABLE `weenie` (
  `class_Id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Weenie Class Id (wcid) / (WCID) / (weenieClassId)',
  `class_Name` varchar(100) NOT NULL COMMENT 'Weenie Class Name (W_????_CLASS)',
  `type` int(11) NOT NULL DEFAULT 0 COMMENT 'WeenieType',
  `last_Modified` datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(),
  PRIMARY KEY (`class_Id`),
  UNIQUE KEY `className_UNIQUE` (`class_Name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Weenies';

DROP TABLE IF EXISTS `weenie_properties_anim_part`;
CREATE TABLE `weenie_properties_anim_part` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `index` tinyint(3) unsigned NOT NULL,
  `animation_Id` int(10) unsigned NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `object_Id_index_uidx` (`object_Id`,`index`),
  CONSTRAINT `wcid_animpart` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Animation Part Changes (from PCAPs) of Weenies';

DROP TABLE IF EXISTS `weenie_properties_attribute`;
CREATE TABLE `weenie_properties_attribute` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyAttribute.????)',
  `init_Level` int(10) unsigned NOT NULL COMMENT 'innate points',
  `level_From_C_P` int(10) unsigned NOT NULL COMMENT 'points raised',
  `c_P_Spent` int(10) unsigned NOT NULL COMMENT 'XP spent on this attribute',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_attribute_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_attribute` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Attribute Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_attribute_2nd`;
CREATE TABLE `weenie_properties_attribute_2nd` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyAttribute2nd.????)',
  `init_Level` int(10) unsigned NOT NULL COMMENT 'innate points',
  `level_From_C_P` int(10) unsigned NOT NULL COMMENT 'points raised',
  `c_P_Spent` int(10) unsigned NOT NULL COMMENT 'XP spent on this attribute',
  `current_Level` int(10) unsigned NOT NULL COMMENT 'current value of the vital',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_attribute2nd_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_attribute2nd` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Attribute2nd (Vital) Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_body_part`;
CREATE TABLE `weenie_properties_body_part` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `key` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertySkill.????)',
  `d_Type` int(11) NOT NULL,
  `d_Val` int(11) NOT NULL,
  `d_Var` float NOT NULL,
  `base_Armor` int(11) NOT NULL,
  `armor_Vs_Slash` int(11) NOT NULL,
  `armor_Vs_Pierce` int(11) NOT NULL,
  `armor_Vs_Bludgeon` int(11) NOT NULL,
  `armor_Vs_Cold` int(11) NOT NULL,
  `armor_Vs_Fire` int(11) NOT NULL,
  `armor_Vs_Acid` int(11) NOT NULL,
  `armor_Vs_Electric` int(11) NOT NULL,
  `armor_Vs_Nether` int(11) NOT NULL,
  `b_h` int(11) NOT NULL,
  `h_l_f` float NOT NULL,
  `m_l_f` float NOT NULL,
  `l_l_f` float NOT NULL,
  `h_r_f` float NOT NULL,
  `m_r_f` float NOT NULL,
  `l_r_f` float NOT NULL,
  `h_l_b` float NOT NULL,
  `m_l_b` float NOT NULL,
  `l_l_b` float NOT NULL,
  `h_r_b` float NOT NULL,
  `m_r_b` float NOT NULL,
  `l_r_b` float NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_bodypart_type_uidx` (`object_Id`,`key`),
  CONSTRAINT `wcid_bodypart` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Body Part Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_book`;
CREATE TABLE `weenie_properties_book` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `max_Num_Pages` int(11) NOT NULL DEFAULT 1 COMMENT 'Maximum number of pages per book',
  `max_Num_Chars_Per_Page` int(11) NOT NULL DEFAULT 1000 COMMENT 'Maximum number of characters per page',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_bookdata_uidx` (`object_Id`),
  CONSTRAINT `wcid_bookdata` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Book Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_book_page_data`;
CREATE TABLE `weenie_properties_book_page_data` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the Book object this page belongs to',
  `page_Id` int(10) unsigned NOT NULL COMMENT 'Id of the page number for this page',
  `author_Id` int(10) unsigned NOT NULL COMMENT 'Id of the Author of this page',
  `author_Name` varchar(255) NOT NULL DEFAULT '' COMMENT 'Character Name of the Author of this page',
  `author_Account` varchar(255) NOT NULL DEFAULT 'prewritten' COMMENT 'Account Name of the Author of this page',
  `ignore_Author` bit(1) NOT NULL COMMENT 'if this is true, any character in the world can change the page',
  `page_Text` text NOT NULL COMMENT 'Text of the Page',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_pageid_uidx` (`object_Id`,`page_Id`),
  CONSTRAINT `wcid_pagedata` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Page Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_bool`;
CREATE TABLE `weenie_properties_bool` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyBool.????)',
  `value` bit(1) NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_bool_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_bool` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Bool Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_create_list`;
CREATE TABLE `weenie_properties_create_list` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `destination_Type` tinyint(4) NOT NULL COMMENT 'Type of Destination the value applies to (DestinationType.????)',
  `weenie_Class_Id` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of object to Create',
  `stack_Size` int(11) NOT NULL DEFAULT 1 COMMENT 'Stack Size of object to create (-1 = infinite)',
  `palette` tinyint(4) NOT NULL COMMENT 'Palette Color of Object',
  `shade` float NOT NULL COMMENT 'Shade of Object''s Palette',
  `try_To_Bond` bit(1) NOT NULL COMMENT 'Unused?',
  PRIMARY KEY (`id`),
  KEY `wcid_createlist` (`object_Id`),
  CONSTRAINT `wcid_createlist` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='CreateList Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_d_i_d`;
CREATE TABLE `weenie_properties_d_i_d` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyDataId.????)',
  `value` int(10) unsigned NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_did_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_did` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='DataID Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_emote`;
CREATE TABLE `weenie_properties_emote` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `category` int(10) unsigned NOT NULL COMMENT 'EmoteCategory',
  `probability` float NOT NULL DEFAULT 1 COMMENT 'Probability of this EmoteSet being chosen',
  `weenie_Class_Id` int(10) unsigned DEFAULT NULL,
  `style` int(10) unsigned DEFAULT NULL,
  `substyle` int(10) unsigned DEFAULT NULL,
  `quest` text DEFAULT NULL,
  `vendor_Type` int(11) DEFAULT NULL,
  `min_Health` float DEFAULT NULL,
  `max_Health` float DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `wcid_emote` (`object_Id`),
  CONSTRAINT `wcid_emote` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Emote Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_emote_action`;
CREATE TABLE `weenie_properties_emote_action` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `emote_Id` int(10) unsigned NOT NULL COMMENT 'Id of the emote this property belongs to',
  `order` int(10) unsigned NOT NULL COMMENT 'Emote Action Sequence Order',
  `type` int(10) unsigned NOT NULL COMMENT 'EmoteType',
  `delay` float NOT NULL DEFAULT 1 COMMENT 'Time to wait before EmoteAction starts execution',
  `extent` float NOT NULL DEFAULT 1 COMMENT '?',
  `motion` int(10) unsigned DEFAULT NULL,
  `message` text DEFAULT NULL,
  `test_String` text DEFAULT NULL,
  `min` int(11) DEFAULT NULL,
  `max` int(11) DEFAULT NULL,
  `min_64` bigint(20) DEFAULT NULL,
  `max_64` bigint(20) DEFAULT NULL,
  `min_Dbl` double DEFAULT NULL,
  `max_Dbl` double DEFAULT NULL,
  `stat` int(11) DEFAULT NULL,
  `display` bit(1) DEFAULT NULL,
  `amount` int(11) DEFAULT NULL,
  `amount_64` bigint(20) DEFAULT NULL,
  `hero_X_P_64` bigint(20) DEFAULT NULL,
  `percent` double DEFAULT NULL,
  `spell_Id` int(11) DEFAULT NULL,
  `wealth_Rating` int(11) DEFAULT NULL,
  `treasure_Class` int(11) DEFAULT NULL,
  `treasure_Type` int(11) DEFAULT NULL,
  `p_Script` int(11) DEFAULT NULL,
  `sound` int(11) DEFAULT NULL,
  `destination_Type` tinyint(4) DEFAULT NULL COMMENT 'Type of Destination the value applies to (DestinationType.????)',
  `weenie_Class_Id` int(10) unsigned DEFAULT NULL COMMENT 'Weenie Class Id of object to Create',
  `stack_Size` int(11) DEFAULT NULL COMMENT 'Stack Size of object to create (-1 = infinite)',
  `palette` int(11) DEFAULT NULL COMMENT 'Palette Color of Object',
  `shade` float DEFAULT NULL COMMENT 'Shade of Object''s Palette',
  `try_To_Bond` bit(1) DEFAULT NULL COMMENT 'Unused?',
  `obj_Cell_Id` int(10) unsigned DEFAULT NULL,
  `origin_X` float DEFAULT NULL,
  `origin_Y` float DEFAULT NULL,
  `origin_Z` float DEFAULT NULL,
  `angles_W` float DEFAULT NULL,
  `angles_X` float DEFAULT NULL,
  `angles_Y` float DEFAULT NULL,
  `angles_Z` float DEFAULT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `emoteid_order_uidx` (`emote_Id`,`order`),
  CONSTRAINT `emoteid_emoteaction` FOREIGN KEY (`emote_Id`) REFERENCES `weenie_properties_emote` (`id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='EmoteAction Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_event_filter`;
CREATE TABLE `weenie_properties_event_filter` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `event` int(11) NOT NULL COMMENT 'Id of Event to filter',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_eventfilter_type_uidx` (`object_Id`,`event`),
  CONSTRAINT `wcid_eventfilter` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='EventFilter Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_float`;
CREATE TABLE `weenie_properties_float` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyFloat.????)',
  `value` double NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_float_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_float` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Float Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_generator`;
CREATE TABLE `weenie_properties_generator` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `probability` float NOT NULL DEFAULT 1,
  `weenie_Class_Id` int(10) unsigned NOT NULL COMMENT 'Weenie Class Id of object to generate',
  `delay` float DEFAULT NULL COMMENT 'Amount of delay before generation',
  `init_Create` int(11) NOT NULL DEFAULT 1 COMMENT 'Number of object to generate initially',
  `max_Create` int(11) NOT NULL DEFAULT 1 COMMENT 'Maximum amount of objects to generate',
  `when_Create` int(10) unsigned NOT NULL DEFAULT 2 COMMENT 'When to generate the weenie object',
  `where_Create` int(10) unsigned NOT NULL DEFAULT 4 COMMENT 'Where to generate the weenie object',
  `stack_Size` int(11) DEFAULT NULL COMMENT 'StackSize of object generated',
  `palette_Id` int(10) unsigned DEFAULT NULL COMMENT 'Palette Color of Object Generated',
  `shade` float DEFAULT NULL COMMENT 'Shade of Object generated''s Palette',
  `obj_Cell_Id` int(10) unsigned DEFAULT NULL,
  `origin_X` float DEFAULT NULL,
  `origin_Y` float DEFAULT NULL,
  `origin_Z` float DEFAULT NULL,
  `angles_W` float DEFAULT NULL,
  `angles_X` float DEFAULT NULL,
  `angles_Y` float DEFAULT NULL,
  `angles_Z` float DEFAULT NULL,
  PRIMARY KEY (`id`),
  KEY `wcid_generator` (`object_Id`),
  CONSTRAINT `wcid_generator` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Generator Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_i_i_d`;
CREATE TABLE `weenie_properties_i_i_d` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyInstanceId.????)',
  `value` int(10) unsigned NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_iid_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_iid` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='InstanceID Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_int`;
CREATE TABLE `weenie_properties_int` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyInt.????)',
  `value` int(11) NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_int_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_int` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Int Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_int64`;
CREATE TABLE `weenie_properties_int64` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyInt64.????)',
  `value` bigint(20) NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_int64_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_int64` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Int64 Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_palette`;
CREATE TABLE `weenie_properties_palette` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `sub_Palette_Id` int(10) unsigned NOT NULL,
  `offset` smallint(5) unsigned NOT NULL,
  `length` smallint(5) unsigned NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `object_Id_subPaletteId_offset_length_uidx` (`object_Id`,`sub_Palette_Id`,`offset`,`length`),
  CONSTRAINT `wcid_palette` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Palette Changes (from PCAPs) of Weenies';

DROP TABLE IF EXISTS `weenie_properties_position`;
CREATE TABLE `weenie_properties_position` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Position',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `position_Type` smallint(5) unsigned NOT NULL COMMENT 'Type of Position the value applies to (PositionType.????)',
  `obj_Cell_Id` int(10) unsigned NOT NULL,
  `origin_X` float NOT NULL,
  `origin_Y` float NOT NULL,
  `origin_Z` float NOT NULL,
  `angles_W` float NOT NULL,
  `angles_X` float NOT NULL,
  `angles_Y` float NOT NULL,
  `angles_Z` float NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_position_type_uidx` (`object_Id`,`position_Type`),
  CONSTRAINT `wcid_position` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Position Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_skill`;
CREATE TABLE `weenie_properties_skill` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertySkill.????)',
  `level_From_P_P` smallint(5) unsigned NOT NULL COMMENT 'points raised',
  `s_a_c` int(10) unsigned NOT NULL COMMENT 'skill state',
  `p_p` int(10) unsigned NOT NULL COMMENT 'XP spent on this skill',
  `init_Level` int(10) unsigned NOT NULL COMMENT 'starting point for advancement of the skill (eg bonus points)',
  `resistance_At_Last_Check` int(10) unsigned NOT NULL COMMENT 'last use difficulty',
  `last_Used_Time` double NOT NULL COMMENT 'time skill was last used',
  `secondary_To` smallint(5) unsigned NOT NULL DEFAULT 0 COMMENT 'Id of the skill this is a secondary skill of',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_skill_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_skill` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Skill Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_spell_book`;
CREATE TABLE `weenie_properties_spell_book` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `spell` int(11) NOT NULL COMMENT 'Id of Spell',
  `probability` float NOT NULL DEFAULT 2 COMMENT 'Chance to cast this spell',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_spellbook_type_uidx` (`object_Id`,`spell`),
  CONSTRAINT `wcid_spellbook` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='SpellBook Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_string`;
CREATE TABLE `weenie_properties_string` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `type` smallint(5) unsigned NOT NULL COMMENT 'Type of Property the value applies to (PropertyString.????)',
  `value` text NOT NULL COMMENT 'Value of this Property',
  PRIMARY KEY (`id`),
  UNIQUE KEY `wcid_string_type_uidx` (`object_Id`,`type`),
  CONSTRAINT `wcid_string` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='String Properties of Weenies';

DROP TABLE IF EXISTS `weenie_properties_texture_map`;
CREATE TABLE `weenie_properties_texture_map` (
  `id` int(10) unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this Property',
  `object_Id` int(10) unsigned NOT NULL COMMENT 'Id of the object this property belongs to',
  `index` tinyint(3) unsigned NOT NULL,
  `old_Id` int(10) unsigned NOT NULL,
  `new_Id` int(10) unsigned NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `object_Id_index_oldId_uidx` (`object_Id`,`index`,`old_Id`),
  CONSTRAINT `wcid_texturemap` FOREIGN KEY (`object_Id`) REFERENCES `weenie` (`class_Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb3 COLLATE=utf8mb3_uca1400_ai_ci COMMENT='Texture Map Changes (from PCAPs) of Weenies';

SET FOREIGN_KEY_CHECKS=1;
